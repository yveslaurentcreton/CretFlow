using System.Net;
using System.Net.Http.Json;
using CretFlow.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

public sealed class InstanceLeaseTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task GetReadyz_RunningInstance_ReturnsOk()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var client = application.CreateClient();

        // Act
        using var response = await client.GetAsync(new Uri("/readyz", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ReadinessBody>(TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        Assert.Equal("Healthy", body.Status);
        Assert.Empty(body.FailedChecks);
    }

    [Fact]
    public async Task GetReadyz_SecondInstanceOnTheSameDataDirectory_ReturnsServiceUnavailableNamingTheLease()
    {
        // Arrange
        using var first = new CretFlowApplication(_directory);
        first.Start();
        using var second = new CretFlowApplication(_directory);
        using var client = second.CreateClient();

        // Act
        using var response = await client.GetAsync(new Uri("/readyz", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ReadinessBody>(TestContext.Current.CancellationToken);
        Assert.NotNull(body);
        Assert.Equal("Unhealthy", body.Status);
        Assert.Equal(["instance lease"], body.FailedChecks);
        using var health = await client.GetAsync(new Uri("/healthz", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    // The renewal timer exists once the start has completed, so the clock moved right after the start counts.
    [Fact]
    public async Task Lease_ThirtySecondsLater_IsRenewedForTwoMinutes()
    {
        // Arrange
        var time = new FakeTimeProvider(Start);
        using var application = new CretFlowApplication(_directory).WithTimeProvider(time);
        application.Start();

        // Act
        time.Advance(TimeSpan.FromSeconds(30));

        // Assert
        var renewedUntil = Start.UtcDateTime + TimeSpan.FromSeconds(30) + TimeSpan.FromMinutes(2);
        await Eventually.WaitUntilAsync(
            $"the lease renewed until {renewedUntil:O}",
            async cancellationToken => (await ReadLeaseAsync(application, cancellationToken)).ExpiresAtUtc == renewedUntil);
        var lease = await ReadLeaseAsync(application, TestContext.Current.CancellationToken);
        Assert.Equal(DateTimeKind.Utc, lease.ExpiresAtUtc.Kind);
    }

    [Fact]
    public async Task Lease_HolderStoppedRenewing_IsTakenOverWithinTwoMinutes()
    {
        // Arrange
        CreateDatabase();
        SqliteFile.Execute(_directory.DatabasePath, $"UPDATE InstanceLease SET Holder = 'killed-instance', ExpiresAtUtc = '{Start.UtcDateTime.AddMinutes(2):yyyy-MM-dd HH:mm:ss}'");
        var time = new FakeTimeProvider(Start);
        using var application = new CretFlowApplication(_directory).WithTimeProvider(time);
        using var client = application.CreateClient();
        using var before = await client.GetAsync(new Uri("/readyz", UriKind.Relative), TestContext.Current.CancellationToken);

        // Act
        time.Advance(TimeSpan.FromMinutes(2));

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, before.StatusCode);
        await Eventually.WaitUntilAsync("/readyz to report the lease taken over", async cancellationToken =>
        {
            using var after = await client.GetAsync(new Uri("/readyz", UriKind.Relative), cancellationToken);
            return after.StatusCode == HttpStatusCode.OK;
        });
    }

    // A host can be stopped by two callers at once; the second must not end, and let the host be disposed,
    // while the first is still releasing the lease. A write lock on the database keeps the release waiting.
    // StopAsync runs on the calling thread up to its first wait, so the second call has decided by the time it returns.
    // A lease service stopped outside the host's own stop counts as a failed background service, so the host stops and
    // its services are disposed meanwhile; the lease is therefore read from the file.
    [Fact]
    public async Task Stop_SecondCallerWhileTheReleaseWaits_WaitsForTheOneRelease()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        application.Start();
        var service = application.Services.GetServices<IHostedService>().OfType<InstanceLeaseService>().Single();
        var lease = application.Services.GetRequiredService<InstanceLeaseHolder>();
        using var writer = SqliteFile.Open(_directory.DatabasePath);
        using var writeLock = writer.BeginTransaction();
        SqliteFile.Execute(writer, "UPDATE InstanceLease SET Holder = Holder");
        var first = Task.Run(() => service.StopAsync(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        await Eventually.WaitUntilAsync("the first stop to begin the release", () => !lease.IsHeld);

        // Act
        var second = service.StopAsync(TestContext.Current.CancellationToken);
        var secondEndedDuringTheRelease = second.IsCompleted;
        writeLock.Rollback();
        await Task.WhenAll(first, second);

        // Assert
        Assert.False(secondEndedDuringTheRelease);
        Assert.Equal("1970-01-01 00:00:00", SqliteFile.Scalar(_directory.DatabasePath, "SELECT ExpiresAtUtc FROM InstanceLease"));
        Assert.Single(application.Logs.Entries, entry => entry.Message == "The instance lease was released");
    }

    // The release cannot finish while the write lock holds, so a dispose that waits for it cannot have ended either.
    [Fact]
    public async Task Dispose_WhileTheReleaseWaits_StopsWithoutErrorAndReleasesOnce()
    {
        // Arrange: no other hosted service on a schedule, whose own failure under the held write lock would be logged
        // with its exception as well.
        var application = new CretFlowApplication(_directory).WithoutPeriodicServices(typeof(InstanceLeaseService));
        application.Start();
        var lease = application.Services.GetRequiredService<InstanceLeaseHolder>();
        using var writer = SqliteFile.Open(_directory.DatabasePath);
        using var writeLock = writer.BeginTransaction();
        SqliteFile.Execute(writer, "UPDATE InstanceLease SET Holder = Holder");

        // Act
        var dispose = Task.Run(application.Dispose, TestContext.Current.CancellationToken);
        await Eventually.WaitUntilAsync("the dispose to begin the release", () => !lease.IsHeld);
        var disposeEndedDuringTheRelease = dispose.IsCompleted;
        writeLock.Rollback();
        var thrown = await Record.ExceptionAsync(() => dispose);

        // Assert
        Assert.False(disposeEndedDuringTheRelease);
        Assert.Null(thrown);
        Assert.Equal("1970-01-01 00:00:00", SqliteFile.Scalar(_directory.DatabasePath, "SELECT ExpiresAtUtc FROM InstanceLease"));
        Assert.Single(application.Logs.Entries, entry => entry.Message == "The instance lease was released");
        Assert.DoesNotContain(application.Logs.Entries, entry => entry.Exception is not null);
    }

    [Fact]
    public async Task TakeOrRenew_AfterTheRelease_DoesNotTakeTheLeaseAgain()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        application.Start();
        var lease = application.Services.GetRequiredService<InstanceLeaseHolder>();
        await lease.ReleaseAsync(TestContext.Current.CancellationToken);

        // Act
        await lease.TakeOrRenewAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.False(lease.IsHeld);
        Assert.Equal(DateTime.UnixEpoch, (await ReadLeaseAsync(application, TestContext.Current.CancellationToken)).ExpiresAtUtc);
    }

    private void CreateDatabase()
    {
        using var application = new CretFlowApplication(_directory);
        application.Start();
        SqliteFile.Execute(_directory.DatabasePath, "UPDATE InstanceLease SET Holder = '', ExpiresAtUtc = '1970-01-01 00:00:00'");
    }

    private static async Task<InstanceLease> ReadLeaseAsync(CretFlowApplication application, CancellationToken cancellationToken)
    {
        var contextFactory = application.Services.GetRequiredService<IDbContextFactory<CretFlowDbContext>>();
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.InstanceLeases.AsNoTracking().SingleAsync(cancellationToken);
    }

    private sealed record ReadinessBody(string Status, IReadOnlyList<string> FailedChecks);
}

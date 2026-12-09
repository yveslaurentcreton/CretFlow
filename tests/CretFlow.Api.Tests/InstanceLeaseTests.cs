using System.Net;
using System.Net.Http.Json;
using CretFlow.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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
        await WaitUntilAsync(async () => (await ReadLeaseAsync(application)).ExpiresAtUtc == renewedUntil);
        var lease = await ReadLeaseAsync(application);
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
        await WaitUntilAsync(async () =>
        {
            using var after = await client.GetAsync(new Uri("/readyz", UriKind.Relative), TestContext.Current.CancellationToken);
            return after.StatusCode == HttpStatusCode.OK;
        });
    }

    private void CreateDatabase()
    {
        using var application = new CretFlowApplication(_directory);
        application.Start();
        SqliteFile.Execute(_directory.DatabasePath, "UPDATE InstanceLease SET Holder = '', ExpiresAtUtc = '1970-01-01 00:00:00'");
    }

    private static async Task<InstanceLease> ReadLeaseAsync(CretFlowApplication application)
    {
        var contextFactory = application.Services.GetRequiredService<IDbContextFactory<CretFlowDbContext>>();
        await using var context = await contextFactory.CreateDbContextAsync(TestContext.Current.CancellationToken);
        return await context.InstanceLeases.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
    }

    // The lease renews on a timer, which runs after the fake clock moves; give it a few real seconds.
    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition was not met within 10 seconds.");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    private sealed record ReadinessBody(string Status, IReadOnlyList<string> FailedChecks);
}

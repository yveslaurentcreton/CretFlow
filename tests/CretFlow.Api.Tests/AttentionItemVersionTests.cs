using System.Globalization;
using System.Net;
using CretFlow.Api.Attention;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// S-055: an attention item's version is its concurrency token (REQ-048). A writer that read an item which another
// writer then resolved, opened again, deleted or gave other details loses its save instead of writing over that change.
// Noting once more that a condition holds leaves the version, so it never costs another writer its save, while it loses
// itself to a change. The writers that are not answers of the owner make a lost save once more on what is stored then.
public sealed class AttentionItemVersionTests : IDisposable
{
    private const string Label = "Contoso";
    private const string ClientId = "client-of-contoso";
    private const string SeededRefreshToken = "synthetic-refresh-token-seeded";
    private const string SeededSecret = "synthetic-client-secret-6";

    private static readonly DateTime FirstSeen = new(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);
    private static readonly AttentionSubject Subject = AttentionSubject.Flow(new Guid("00000000-0000-0000-0000-000000000041"));
    private static readonly AttentionSubject OtherSubject = AttentionSubject.Flow(new Guid("00000000-0000-0000-0000-000000000042"));
    private static readonly AttentionDetails OneFailed = new() { Action = AttentionActions.RetryItems, Count = 1 };
    private static readonly AttentionDetails TwoFailed = new() { Action = AttentionActions.RetryItems, Count = 2 };
    private static readonly AttentionDetails UsageLimit = new() { Reason = "googleQuota", ProviderCode = "quotaExceeded", Action = AttentionActions.ResumeFlow };

    private readonly TestDirectory _directory = new();
    private readonly FakeTokenEndpoint _tokenEndpoint = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(FirstSeen, TimeSpan.Zero));
    private readonly Interference _interference = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Save_ItemResolvedByAnotherWriterSinceItWasRead_LosesAndKeepsTheOtherWritersChange()
    {
        // Arrange
        using var application = Application();
        await ChangeAsync(application, items => items.RaiseAsync(AttentionKinds.FlowItemFailed, Subject, OneFailed, FirstSeen, Token));
        await using var stale = application.Services.CreateAsyncScope();
        var read = await stale.ServiceProvider.GetRequiredService<IAttentionItemRepository>().FindOpenAsync(AttentionKinds.FlowItemFailed, Subject, Token);
        await ChangeAsync(application, items => items.ResolveAsync(AttentionKinds.FlowItemFailed, Subject, FirstSeen.AddHours(1), Token));

        // Act
        read!.SeeAgain(TwoFailed, FirstSeen.AddHours(2));
        var lost = await Record.ExceptionAsync(() => stale.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(Token));

        // Assert
        Assert.IsType<ConcurrentUpdateException>(lost);
        Assert.Equal((1L, "2026-12-10 10:00:00", "2026-12-10 09:00:00", """{"action":"retryItems","count":1}"""), Stored(AttentionKinds.FlowItemFailed));
    }

    // Every change of what an item is or says is one version: resolved, opened again, other details.
    [Fact]
    public async Task Save_ItemResolvedOpenedAgainAndGivenOtherDetails_AdvancesTheVersionEachTime()
    {
        // Arrange
        using var application = Application();
        await ChangeAsync(application, items => items.RaiseAsync(AttentionKinds.FlowGoogleUsageLimit, Subject, UsageLimit, FirstSeen, Token));
        var opened = Version(AttentionKinds.FlowGoogleUsageLimit);

        // Act
        await ChangeAsync(application, items => items.ResolveAsync(AttentionKinds.FlowGoogleUsageLimit, Subject, FirstSeen.AddHours(1), Token));
        var resolved = Version(AttentionKinds.FlowGoogleUsageLimit);
        await ChangeAsync(application, items => items.RaiseAgainAsync(AttentionKinds.FlowGoogleUsageLimit, Subject, UsageLimit, clearedAt: null, FirstSeen.AddHours(2), Token));
        var openedAgain = Version(AttentionKinds.FlowGoogleUsageLimit);
        await ChangeAsync(application, items => items.RaiseAsync(AttentionKinds.FlowGoogleUsageLimit, Subject, UsageLimit with { Count = 3 }, FirstSeen.AddHours(2), Token));
        var otherDetails = Version(AttentionKinds.FlowGoogleUsageLimit);

        // Assert
        Assert.Equal((0L, 1L, 2L, 3L), (opened, resolved, openedAgain, otherDetails));
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM AttentionItems"));
    }

    // When an item was last seen is no part of what a writer decides on, so that change alone keeps the version: the
    // other writer, who read the item before, still resolves it, and both changes are stored.
    [Fact]
    public async Task Save_ItemOnlySeenAgainByAnotherWriterSinceItWasRead_StillSavesAndKeepsBothChanges()
    {
        // Arrange
        using var application = Application();
        await ChangeAsync(application, items => items.RaiseAsync(AttentionKinds.FlowItemFailed, Subject, OneFailed, FirstSeen, Token));
        await using var earlier = application.Services.CreateAsyncScope();
        var read = await earlier.ServiceProvider.GetRequiredService<IAttentionItemRepository>().FindOpenAsync(AttentionKinds.FlowItemFailed, Subject, Token);
        await ChangeAsync(application, items => items.SeeAgainAsync(AttentionKinds.FlowItemFailed, Subject, FirstSeen.AddHours(1), Token));
        var afterSeenAgain = Stored(AttentionKinds.FlowItemFailed);

        // Act
        read!.Resolve(FirstSeen.AddHours(2));
        await earlier.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(Token);

        // Assert
        Assert.Equal((0L, (string?)null, "2026-12-10 10:00:00", """{"action":"retryItems","count":1}"""), afterSeenAgain);
        Assert.Equal((1L, "2026-12-10 11:00:00", "2026-12-10 10:00:00", """{"action":"retryItems","count":1}"""), Stored(AttentionKinds.FlowItemFailed));
    }

    // The other way round: seeing an item again loses to a change made since it was read.
    [Fact]
    public async Task Save_ItemSeenAgainAfterAnotherWriterGaveItOtherDetails_Loses()
    {
        // Arrange
        using var application = Application();
        await ChangeAsync(application, items => items.RaiseAsync(AttentionKinds.FlowItemFailed, Subject, OneFailed, FirstSeen, Token));
        await using var stale = application.Services.CreateAsyncScope();
        var read = await stale.ServiceProvider.GetRequiredService<IAttentionItemRepository>().FindOpenAsync(AttentionKinds.FlowItemFailed, Subject, Token);
        await ChangeAsync(application, items => items.RaiseAsync(AttentionKinds.FlowItemFailed, Subject, TwoFailed, FirstSeen.AddHours(1), Token));

        // Act
        read!.SeeAgain(details: null, FirstSeen.AddHours(2));
        var lost = await Record.ExceptionAsync(() => stale.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(Token));

        // Assert
        Assert.IsType<ConcurrentUpdateException>(lost);
        Assert.Equal((1L, (string?)null, "2026-12-10 10:00:00", """{"action":"retryItems","count":2}"""), Stored(AttentionKinds.FlowItemFailed));
    }

    // The daily clean-up deletes the items resolved more than 30 days ago. A pause that comes back opens its resolved
    // item again; when that happens between the clean-up's read and its delete, the item is kept, and the clean-up
    // deletes the others on what is stored then.
    [Fact]
    public async Task CleanUp_ResolvedItemOpenedAgainBetweenItsReadAndItsDelete_KeepsThatItemAndDeletesTheOthers()
    {
        // Arrange
        using var application = Application();
        await ChangeAsync(application, async items =>
        {
            await items.RaiseAsync(AttentionKinds.FlowGoogleUsageLimit, Subject, UsageLimit, FirstSeen, Token);
            await items.RaiseAsync(AttentionKinds.FlowGoogleUsageLimit, OtherSubject, UsageLimit, FirstSeen, Token);
        });
        await ChangeAsync(application, async items =>
        {
            await items.ResolveAsync(AttentionKinds.FlowGoogleUsageLimit, Subject, FirstSeen.AddHours(1), Token);
            await items.ResolveAsync(AttentionKinds.FlowGoogleUsageLimit, OtherSubject, FirstSeen.AddHours(1), Token);
        });
        _clock.Advance(TimeSpan.FromDays(31));
        var now = _clock.GetUtcNow().UtcDateTime;
        _interference.BeforeNextSave(() => ChangeAsync(application, items => items.RaiseAgainAsync(AttentionKinds.FlowGoogleUsageLimit, Subject, UsageLimit, clearedAt: null, now, Token)));

        // Act
        await using (var scope = application.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<RemoveResolvedAttentionItems>().ExecuteAsync(Token);
        }

        // Assert
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM AttentionItems"));
        Assert.Equal(
            (Subject.Id.ToString().ToUpperInvariant(), DBNull.Value),
            (SqliteFile.Scalar(_directory.DatabasePath, "SELECT SubjectId FROM AttentionItems"), SqliteFile.Scalar(_directory.DatabasePath, "SELECT ResolvedAt FROM AttentionItems")));
    }

    // A request for a token of a connection that needs re-authorization only notes that its item was seen. Another
    // writer changes the item between that read and its save: the note is made once more on the item as it is then, and
    // nothing is logged as lost.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TokenRequest_ItemChangedBetweenItsReadAndTheSaveOfWhenItWasLastSeen_NotesItOnWhatIsStoredThen(bool resolvedMeanwhile)
    {
        // Arrange
        using var application = Application();
        var connectionId = await ConnectionSeed.ConnectedAsync(application, Label, SeededRefreshToken, SeededSecret);
        _tokenEndpoint.KnowRefreshToken(SeededRefreshToken, ClientId, SeededSecret, [SyntheticAuthorizationProfile.RequiredScope]);
        _tokenEndpoint.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");
        var source = application.Services.GetRequiredService<IAccessTokenSource>();
        Assert.IsType<AccessTokenResult.ReauthorizationRequired>(await source.GetAccessTokenAsync(connectionId, Token));
        var subject = AttentionSubject.Connection(connectionId);
        _clock.Advance(TimeSpan.FromMinutes(5));
        var policyBlocked = new AttentionDetails { Reason = "policyBlocked", Action = AttentionActions.Reauthorize };
        _interference.BeforeNextSave(() => ChangeAsync(application, items => resolvedMeanwhile
            ? items.ResolveAsync(AttentionKinds.ConnectionReauthorizationRequired, subject, FirstSeen.AddMinutes(1), Token)
            : items.RaiseAsync(AttentionKinds.ConnectionReauthorizationRequired, subject, policyBlocked, FirstSeen, Token)));

        // Act
        var result = await source.GetAccessTokenAsync(connectionId, Token);

        // Assert
        Assert.IsType<AccessTokenResult.ReauthorizationRequired>(result);
        Assert.True(_interference.Happened);
        var stored = Stored(AttentionKinds.ConnectionReauthorizationRequired);
        Assert.Equal(
            resolvedMeanwhile ? ((string?)"2026-12-10 09:01:00", "2026-12-10 09:00:00") : ((string?)null, "2026-12-10 09:05:00"),
            (stored.ResolvedAt, stored.LastSeenAt));
        Assert.Equal(resolvedMeanwhile, !stored.Details.Contains("policyBlocked", StringComparison.Ordinal));
        Assert.DoesNotContain(application.Logs.Entries, entry => entry.Level >= LogLevel.Warning && entry.Message.Contains("last seen", StringComparison.Ordinal));
    }

    // The hourly check notes that a secret still expires soon. The owner replaces the secret between the check's read
    // and its save, which resolves the item: the check is made once more on what is stored then, where nothing expires.
    [Fact]
    public async Task SecretExpiryCheck_SecretReplacedBetweenItsReadAndItsSave_IsMadeAgainAndLeavesTheItemResolved()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectionSeed.ConnectedAsync(application, Label, SeededRefreshToken, SeededSecret, secretExpiresOn: new DateOnly(2027, 1, 8));
        await CheckSecretsAsync(application);
        Assert.Equal((0L, (string?)null), (Stored(AttentionKinds.ConnectionSecretExpiresSoon).Version, Stored(AttentionKinds.ConnectionSecretExpiresSoon).ResolvedAt));
        _clock.Advance(TimeSpan.FromHours(1));
        _interference.BeforeNextSave(async () => Assert.Equal(
            HttpStatusCode.NoContent,
            await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{connectionId}/secret", new { secret = "synthetic-client-secret-7", secretExpiresOn = new DateOnly(2027, 12, 10) })));

        // Act
        var failure = await Record.ExceptionAsync(() => CheckSecretsAsync(application));

        // Assert
        Assert.Null(failure);
        Assert.True(_interference.Happened);
        Assert.Equal((1L, "2026-12-10 10:00:00", "2026-12-10 09:00:00"), (Stored(AttentionKinds.ConnectionSecretExpiresSoon).Version, Stored(AttentionKinds.ConnectionSecretExpiresSoon).ResolvedAt, Stored(AttentionKinds.ConnectionSecretExpiresSoon).LastSeenAt));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task CheckSecretsAsync(CretFlowApplication application)
    {
        await using var scope = application.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CheckSecretExpiry>().ExecuteAsync(Token);
    }

    // One writer: a change of attention items in a unit of work of its own.
    private static async Task ChangeAsync(CretFlowApplication application, Func<AttentionItems, Task> change)
    {
        await using var scope = application.Services.CreateAsyncScope();
        await change(scope.ServiceProvider.GetRequiredService<AttentionItems>());
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(Token);
    }

    private long Version(string kind) => Stored(kind).Version;

    // The one item of the kind as it is stored.
    private (long Version, string? ResolvedAt, string LastSeenAt, string Details) Stored(string kind)
    {
        using var connection = SqliteFile.Open(_directory.DatabasePath);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Version, ResolvedAt, LastSeenAt, Details FROM AttentionItems WHERE Kind = $kind";
        command.Parameters.AddWithValue("$kind", kind);
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        var stored = (reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2), reader.GetString(3));
        Assert.False(reader.Read());
        return stored;
    }

    // No periodic service works beside the test: it runs the checks and the clean-up itself.
    private CretFlowApplication Application() =>
        new CretFlowApplication(_directory)
            .WithSyntheticProfiles()
            .WithTokenEndpoint(_tokenEndpoint)
            .WithTimeProvider(_clock)
            .WithoutPeriodicServices()
            .WithServices(services => services.AddScoped<IUnitOfWork>(provider => new InterferedUnitOfWork(provider.GetRequiredService<CretFlowDbContext>(), _interference)));

    // What another writer does right before the next save, once.
    private sealed class Interference
    {
        private Func<Task>? _act;

        public bool Happened { get; private set; }

        public void BeforeNextSave(Func<Task> act) => _act = act;

        public async Task ActAsync()
        {
            if (Interlocked.Exchange(ref _act, null) is { } act)
            {
                await act();
                Happened = true;
            }
        }
    }

    private sealed class InterferedUnitOfWork(IUnitOfWork database, Interference interference) : IUnitOfWork
    {
        public async Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            await interference.ActAsync();
            return await database.SaveChangesAsync(cancellationToken);
        }

        public void DiscardChanges() => database.DiscardChanges();
    }
}

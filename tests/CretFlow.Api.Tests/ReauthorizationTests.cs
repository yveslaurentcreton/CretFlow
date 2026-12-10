using System.Net;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// A refresh that fails for good (REQ-010, S-015): only an OAuth error response moves the connection to "Re-authorization
// required", the move runs under the connection's version check, and the access token in memory goes with it.
public sealed class ReauthorizationTests : IDisposable
{
    private const string Label = "Contoso";
    private const string ClientId = "client-of-contoso";
    private const string SeededRefreshToken = "synthetic-refresh-token-seeded";
    private const string SeededSecret = "synthetic-client-secret-6";

    private readonly TestDirectory _directory = new();
    private readonly FakeTokenEndpoint _tokenEndpoint = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));
    private readonly SaveHook _saveHook = new();

    public void Dispose() => _directory.Dispose();

    public static TheoryData<string, ReauthorizationReason> PermanentErrors() => new()
    {
        { "invalid_grant", ReauthorizationReason.GrantRejected },
        { "interaction_required", ReauthorizationReason.GrantRejected },
        { "consent_required", ReauthorizationReason.GrantRejected },
        { "admin_policy_enforced", ReauthorizationReason.PolicyBlocked },
        { "invalid_client", ReauthorizationReason.ClientRejected },
        { "unauthorized_client", ReauthorizationReason.ClientRejected },
        { "deleted_client", ReauthorizationReason.ClientRejected },
        { "synthetic_unknown_error", ReauthorizationReason.GrantRejected },
    };

    [Theory]
    [MemberData(nameof(PermanentErrors))]
    public async Task Refresh_OAuthErrorThatNeedsTheOwner_MovesTheConnectionToReauthorizationRequired(string error, ReauthorizationReason reason)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application);
        _tokenEndpoint.AnswerNext(HttpStatusCode.BadRequest, error);

        // Act
        var result = await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
        var again = await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(reason, Assert.IsType<AccessTokenResult.ReauthorizationRequired>(result).Reason);
        Assert.Equal(reason, Assert.IsType<AccessTokenResult.ReauthorizationRequired>(again).Reason);
        Assert.Equal(1, _tokenEndpoint.RequestCount);
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal("reauthorizationRequired", connection.GetProperty("state").GetString());
        Assert.Equal(ConnectionApiValues.Of(reason), connection.GetProperty("reason").GetString());
        Assert.Equal(error, connection.GetProperty("providerCode").GetString());
        Assert.Equal(SeededRefreshToken, StoredRefreshToken(application));
        var item = Assert.Single(await AttentionTests.ItemsAsync(browser));
        Assert.Equal(ConnectionApiValues.Of(reason), item.GetProperty("details").GetProperty("reason").GetString());
        Assert.Equal(error, item.GetProperty("details").GetProperty("providerCode").GetString());
        Assert.Equal("refresh", item.GetProperty("details").GetProperty("stage").GetString());
    }

    [Fact]
    public async Task Refresh_ResponseWithoutARequiredScope_MovesTheConnectionToReauthorizationRequiredForTheScope()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application);
        _tokenEndpoint.GrantedScopes = ["openid"];

        // Act
        var result = await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(ReauthorizationReason.ScopeMissing, Assert.IsType<AccessTokenResult.ReauthorizationRequired>(result).Reason);
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal("reauthorizationRequired", connection.GetProperty("state").GetString());
        Assert.Equal("scopeMissing", connection.GetProperty("reason").GetString());
        Assert.Equal([SyntheticAuthorizationProfile.RequiredScope], connection.GetProperty("grantedScopes").EnumerateArray().Select(scope => scope.GetString()));
        var details = Assert.Single(await AttentionTests.ItemsAsync(browser)).GetProperty("details");
        Assert.Equal("scopeMissing", details.GetProperty("reason").GetString());
        Assert.Equal(SyntheticAuthorizationProfile.RequiredScope, details.GetProperty("scope").GetString());
    }

    [Fact]
    public async Task Refresh_StoredRefreshTokenThatDoesNotDecrypt_MovesTheConnectionToKeysMissingAndSendsNothing()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application);
        SqliteFile.Execute(_directory.DatabasePath, "UPDATE Connections SET RefreshToken = 'not-a-protected-value'");

        // Act
        var result = await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(ReauthorizationReason.KeysMissing, Assert.IsType<AccessTokenResult.ReauthorizationRequired>(result).Reason);
        Assert.Equal(0, _tokenEndpoint.RequestCount);
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal(("reauthorizationRequired", "keysMissing"), (connection.GetProperty("state").GetString(), connection.GetProperty("reason").GetString()));
        Assert.Equal("not-a-protected-value", ConnectionSeed.StoredValues(_directory, Label).RefreshToken);
        Assert.Equal("keysMissing", Assert.Single(await AttentionTests.ItemsAsync(browser)).GetProperty("details").GetProperty("reason").GetString());
    }

    public static TheoryData<HttpStatusCode, string?, string?, string?> TransientAnswers() => new()
    {
        { HttpStatusCode.ServiceUnavailable, null, null, null },
        { HttpStatusCode.InternalServerError, null, null, null },
        { HttpStatusCode.TooManyRequests, null, null, null },
        { HttpStatusCode.RequestTimeout, null, null, null },
        { HttpStatusCode.BadRequest, "temporarily_unavailable", null, null },
        { HttpStatusCode.InternalServerError, "server_error", null, null },
        { HttpStatusCode.Forbidden, null, null, null },
        { HttpStatusCode.NotFound, null, null, null },
        { HttpStatusCode.Forbidden, null, "text/html", "<html><body>Blocked by a synthetic filter</body></html>" },
        { HttpStatusCode.NotFound, null, "text/plain", "synthetic proxy: no such path" },
        { HttpStatusCode.BadRequest, null, "application/json", "{ not json" },
        { HttpStatusCode.OK, null, "application/json", "{\"token_type\":\"Bearer\"}" },
        { HttpStatusCode.OK, null, "text/html", "<html>synthetic captive portal</html>" },
        { HttpStatusCode.Unauthorized, null, "application/json", "{\"message\":\"synthetic proxy refusal\"}" },
    };

    // Rule 1 of the security review: whatever does not carry an OAuth error leaves the connection as it is, however
    // often it happens.
    [Theory]
    [MemberData(nameof(TransientAnswers))]
    public async Task Refresh_AnswerWithoutAnOAuthErrorThatNeedsTheOwner_LeavesTheConnectionConnectedHoweverOftenItComes(
        HttpStatusCode statusCode,
        string? error,
        string? mediaType,
        string? body)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application);
        var results = new List<AccessTokenResult>();

        // Act
        for (var round = 0; round < 10; round++)
        {
            for (var answer = 0; answer < 4; answer++)
            {
                if (body is null)
                {
                    _tokenEndpoint.AnswerNext(statusCode, error);
                }
                else
                {
                    _tokenEndpoint.AnswerNextWithBody(statusCode, mediaType!, body);
                }
            }

            results.Add(await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
            _clock.Advance(TimeSpan.FromMinutes(6));
        }

        // Assert
        Assert.All(results, result => Assert.IsType<AccessTokenResult.TemporarilyUnavailable>(result));
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal("connected", connection.GetProperty("state").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, connection.GetProperty("reason").ValueKind);
        Assert.Equal(SeededRefreshToken, StoredRefreshToken(application));
        Assert.Empty(await AttentionTests.ItemsAsync(browser));
    }

    [Fact]
    public async Task Refresh_ConnectionThatFailsAgainAndAgain_LeavesTheConnectionConnected()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application);

        // Act
        for (var round = 0; round < 10; round++)
        {
            for (var answer = 0; answer < 4; answer++)
            {
                _tokenEndpoint.FailNextConnection();
            }

            Assert.IsType<AccessTokenResult.TemporarilyUnavailable>(await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        }

        // Assert
        Assert.Equal("connected", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    // Rule 2 of the security review: the owner re-authorizes between the token endpoint's invalid_grant and the save
    // that would record it. The change is dropped and the new grant stays.
    [Fact]
    public async Task Refresh_FailsForGoodWhileAReauthorizationCompletesBeforeItsSave_DropsTheChangeAndKeepsTheNewGrant()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
        (await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId)).Redirect.Dispose();
        _clock.Advance(TimeSpan.FromHours(1));
        _tokenEndpoint.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");
        Guid? reauthorizationId = null;
        _saveHook.BeforeSaveOfAConnectionThatNeedsReauthorization = async () =>
        {
            var (reauthorization, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
            redirect.Dispose();
            reauthorizationId = reauthorization.AuthorizationId;
        };

        // Act
        var held = await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
        var storedAfterHeld = StoredRefreshToken(application, "Contoso");
        _clock.Advance(TimeSpan.FromHours(1));
        var next = await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(reauthorizationId);
        Assert.Equal("completed", (await OAuthFlow.OutcomeAsync(browser, connectionId, reauthorizationId.Value)).GetProperty("status").GetString());
        Assert.IsType<AccessTokenResult.TemporarilyUnavailable>(held);
        var redemptions = _tokenEndpoint.Requests.Where(request => request.GrantType == "authorization_code").ToList();
        Assert.Equal(2, redemptions.Count);
        Assert.Equal("synthetic-refresh-token-5", storedAfterHeld);
        Assert.IsType<AccessTokenResult.Issued>(next);
        Assert.Equal("synthetic-refresh-token-5", _tokenEndpoint.Requests[^1].Form["refresh_token"]);
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal("connected", connection.GetProperty("state").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, connection.GetProperty("reason").ValueKind);
        Assert.Empty(await AttentionTests.ItemsAsync(browser));
        Assert.Empty(await AttentionTests.ItemsAsync(browser, "resolved"));
    }

    // Rule 3 of the security review: the access token in memory goes in the step that moves the connection.
    [Fact]
    public async Task Refresh_FailsForGood_DropsTheAccessTokenInMemoryAndNoCallerGetsItAfterwards()
    {
        // Arrange
        using var application = Application();
        var connectionId = await SeedAsync(application);
        var first = Assert.IsType<AccessTokenResult.Issued>(await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        _clock.Advance(TimeSpan.FromMinutes(56));
        _tokenEndpoint.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");
        var cache = application.Services.GetRequiredService<AccessTokenCache>();
        Assert.Equal(first.AccessToken, cache.Find(connectionId)?.AccessToken);

        // Act
        var results = new List<AccessTokenResult>();
        for (var i = 0; i < 5; i++)
        {
            results.Add(await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        }

        // Assert
        Assert.All(results, result => Assert.IsType<AccessTokenResult.ReauthorizationRequired>(result));
        Assert.Null(cache.Find(connectionId));
    }

    [Fact]
    public async Task StoredCredentialsCheck_KeysMissingWhileAFreshTokenIsInMemory_DropsTheToken()
    {
        // Arrange
        using var application = Application();
        var connectionId = await SeedAsync(application);
        Assert.IsType<AccessTokenResult.Issued>(await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        SqliteFile.Execute(_directory.DatabasePath, "UPDATE Connections SET RefreshToken = 'not-a-protected-value'");

        // Act
        await using (var scope = application.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<CheckStoredCredentials>().ExecuteAsync(TestContext.Current.CancellationToken);
        }

        var result = await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(ReauthorizationReason.KeysMissing, Assert.IsType<AccessTokenResult.ReauthorizationRequired>(result).Reason);
        Assert.Null(application.Services.GetRequiredService<AccessTokenCache>().Find(connectionId));
        Assert.Equal(1, _tokenEndpoint.RequestCount);
    }

    [Fact]
    public void AccessTokenCache_TokenOfAnEarlierVersionAfterTheConnectionWasSetAside_IsNotRemembered()
    {
        // Arrange
        var cache = new AccessTokenCache();
        var connectionId = Guid.NewGuid();
        var token = new CachedAccessToken("synthetic-access-token-1", DateTimeOffset.UtcNow.AddHours(1));
        cache.Remember(connectionId, token, connectionVersion: 3);

        // Act
        cache.Revoke(connectionId, connectionVersion: 5);
        var afterRevoke = cache.Find(connectionId);
        cache.Remember(connectionId, token, connectionVersion: 4);
        var stale = cache.Find(connectionId);
        cache.Remember(connectionId, token, connectionVersion: 6);

        // Assert
        Assert.Null(afterRevoke);
        Assert.Null(stale);
        Assert.Equal(token, cache.Find(connectionId));
    }

    // S-043: the cache keeps the token of the newest connection version it was given.
    [Fact]
    public void AccessTokenCache_TokenOfALowerVersionThanTheCachedOne_IsDroppedAndAnEqualOrHigherOneReplacesIt()
    {
        // Arrange
        var cache = new AccessTokenCache();
        var connectionId = Guid.NewGuid();
        var expiresAt = DateTimeOffset.UtcNow.AddHours(1);
        var newest = new CachedAccessToken("synthetic-access-token-1", expiresAt);
        var older = new CachedAccessToken("synthetic-access-token-2", expiresAt);
        var equal = new CachedAccessToken("synthetic-access-token-3", expiresAt);
        var higher = new CachedAccessToken("synthetic-access-token-4", expiresAt);
        var afterRevoke = new CachedAccessToken("synthetic-access-token-5", expiresAt);
        cache.Remember(connectionId, newest, connectionVersion: 5);

        // Act
        cache.Remember(connectionId, older, connectionVersion: 4);
        var afterOlder = cache.Find(connectionId);
        cache.Remember(connectionId, equal, connectionVersion: 5);
        var afterEqual = cache.Find(connectionId);
        cache.Remember(connectionId, higher, connectionVersion: 6);
        var afterHigher = cache.Find(connectionId);
        cache.Revoke(connectionId, connectionVersion: 8);
        cache.Remember(connectionId, afterRevoke, connectionVersion: 7);
        var belowRevocation = cache.Find(connectionId);
        cache.Remember(connectionId, afterRevoke, connectionVersion: 8);

        // Assert
        Assert.Equal(newest.AccessToken, afterOlder?.AccessToken);
        Assert.Equal(equal.AccessToken, afterEqual?.AccessToken);
        Assert.Equal(higher.AccessToken, afterHigher?.AccessToken);
        Assert.Null(belowRevocation);
        Assert.Equal(afterRevoke.AccessToken, cache.Find(connectionId)?.AccessToken);
    }

    private static IAccessTokenSource Source(CretFlowApplication application) => application.Services.GetRequiredService<IAccessTokenSource>();

    private async Task<Guid> SeedAsync(CretFlowApplication application)
    {
        var connectionId = await ConnectionSeed.ConnectedAsync(application, Label, SeededRefreshToken, SeededSecret);
        _tokenEndpoint.KnowRefreshToken(SeededRefreshToken, ClientId, SeededSecret, [SyntheticAuthorizationProfile.RequiredScope]);
        return connectionId;
    }

    private string StoredRefreshToken(CretFlowApplication application, string label = Label) =>
        ConnectionSeed.Unprotect(application, CredentialKind.RefreshToken, ConnectionSeed.StoredValues(_directory, label).RefreshToken!);

    private CretFlowApplication Application() =>
        new CretFlowApplication(_directory)
            .WithSyntheticProfiles()
            .WithTokenEndpoint(_tokenEndpoint)
            .WithTimeProvider(_clock)
            .WithServices(services => services.AddScoped<IUnitOfWork>(provider => new HookedUnitOfWork(provider.GetRequiredService<CretFlowDbContext>(), _saveHook)));

    private sealed class SaveHook
    {
        private Func<Task>? _beforeSave;

        // Runs once, before the first save that would set a connection aside for re-authorization.
        public Func<Task>? BeforeSaveOfAConnectionThatNeedsReauthorization
        {
            set => _beforeSave = value;
        }

        public Func<Task>? Take() => Interlocked.Exchange(ref _beforeSave, null);
    }

    // Lets a second writer in right before the save of the first one, after it decided what to save.
    private sealed class HookedUnitOfWork(CretFlowDbContext database, SaveHook hook) : IUnitOfWork
    {
        private readonly CretFlowDbContext _database = database;
        private readonly SaveHook _hook = hook;

        public async Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            _database.ChangeTracker.DetectChanges();
            var setsAside = _database.ChangeTracker.Entries<Connection>()
                .Any(entry => entry.State is EntityState.Modified && entry.Entity.State is ConnectionState.ReauthorizationRequired);
            if (setsAside && _hook.Take() is { } beforeSave)
            {
                await beforeSave();
            }

            return await ((IUnitOfWork)_database).SaveChangesAsync(cancellationToken);
        }

        public void DiscardChanges() => ((IUnitOfWork)_database).DiscardChanges();
    }
}

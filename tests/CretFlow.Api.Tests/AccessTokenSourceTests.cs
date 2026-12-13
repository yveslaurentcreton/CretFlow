using System.Net;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// Access tokens for the rest of the application (REQ-009): held in memory, refreshed with one request per connection
// at a time, the rotated refresh token stored with the refresh, transient failures retried.
public sealed class AccessTokenSourceTests : IDisposable
{
    private const string Label = "Contoso";
    private const string ClientId = "client-of-contoso";
    private const string SeededRefreshToken = "synthetic-refresh-token-seeded";
    private const string SeededSecret = "synthetic-client-secret-6";

    private readonly TestDirectory _directory = new();
    private readonly FakeTokenEndpoint _tokenEndpoint = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly SaveSwitch _saves = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task GetAccessTokenAsync_TwoCallersAtTheSameMoment_CallTheTokenEndpointOnceAndBothGetTheSameToken()
    {
        // Arrange
        using var application = Application();
        var connectionId = await SeedAsync(application);
        var source = application.Services.GetRequiredService<IAccessTokenSource>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tokenEndpoint.Gate = gate;

        // Act
        var first = source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
        await Eventually.WaitUntilAsync("the first refresh at the token endpoint", () => _tokenEndpoint.RequestCount == 1);
        var second = source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
        gate.SetResult();
        var results = await Task.WhenAll(first, second);

        // Assert
        Assert.Equal(1, _tokenEndpoint.RequestCount);
        var firstToken = Assert.IsType<AccessTokenResult.Issued>(results[0]);
        var secondToken = Assert.IsType<AccessTokenResult.Issued>(results[1]);
        Assert.Equal(firstToken.AccessToken, secondToken.AccessToken);
    }

    [Fact]
    public async Task GetAccessTokenAsync_TokenWithMoreOrLessThanFiveMinutesLeft_IsUsedOrRefreshed()
    {
        // Arrange
        using var application = Application();
        var connectionId = await SeedAsync(application);
        var source = application.Services.GetRequiredService<IAccessTokenSource>();
        var first = Assert.IsType<AccessTokenResult.Issued>(await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));

        // Act
        _clock.Advance(TimeSpan.FromMinutes(55) - TimeSpan.FromSeconds(1));
        var stillValid = await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
        _clock.Advance(TimeSpan.FromSeconds(1));
        var refreshed = await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(first.AccessToken, Assert.IsType<AccessTokenResult.Issued>(stillValid).AccessToken);
        Assert.NotEqual(first.AccessToken, Assert.IsType<AccessTokenResult.Issued>(refreshed).AccessToken);
        Assert.Equal(2, _tokenEndpoint.RequestCount);
    }

    [Fact]
    public async Task GetAccessTokenAsync_RefreshWithANewRefreshToken_StoresItAndKeepsTheOldOneWhenTheSaveFails()
    {
        // Arrange
        using var application = Application();
        var connectionId = await SeedAsync(application);
        var source = application.Services.GetRequiredService<IAccessTokenSource>();

        // Act
        _saves.FailNext = true;
        var failedSave = await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
        var afterFailedSave = StoredRefreshToken(application);
        var retried = await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<AccessTokenResult.TemporarilyUnavailable>(failedSave);
        Assert.Equal(SeededRefreshToken, afterFailedSave);
        Assert.IsType<AccessTokenResult.Issued>(retried);
        Assert.Equal([SeededRefreshToken, SeededRefreshToken], _tokenEndpoint.Requests.Select(request => request.Form["refresh_token"]));
        Assert.Equal(SeededSecret, _tokenEndpoint.Requests[^1].Form["client_secret"]);
        Assert.Equal("synthetic-refresh-token-3", StoredRefreshToken(application));
    }

    [Fact]
    public async Task GetAccessTokenAsync_ProviderWithoutRotation_KeepsTheStoredRefreshToken()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application);
        _tokenEndpoint.RotatesRefreshTokens = false;

        // Act
        var result = await application.Services.GetRequiredService<IAccessTokenSource>().GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<AccessTokenResult.Issued>(result);
        Assert.Equal(SeededRefreshToken, StoredRefreshToken(application));
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, connection.GetProperty("lastRefreshAt").GetDateTime().ToUniversalTime());
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, null)]
    [InlineData(HttpStatusCode.TooManyRequests, null)]
    [InlineData(HttpStatusCode.BadRequest, "temporarily_unavailable")]
    public async Task GetAccessTokenAsync_TransientFailureTwiceThenSuccess_YieldsATokenAfterThreeRequestsAndStaysConnected(HttpStatusCode statusCode, string? error)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application);
        _tokenEndpoint.AnswerNext(statusCode, error);
        _tokenEndpoint.AnswerNext(statusCode, error);

        // Act
        var result = await application.Services.GetRequiredService<IAccessTokenSource>().GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<AccessTokenResult.Issued>(result);
        Assert.Equal(3, _tokenEndpoint.RequestCount);
        Assert.Equal("connected", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task GetAccessTokenAsync_TransientFailureBeyondTheRetries_IsTemporarilyUnavailableAndChangesNothing()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application);
        for (var i = 0; i < 4; i++)
        {
            _tokenEndpoint.AnswerNext(HttpStatusCode.ServiceUnavailable);
        }

        // Act
        var result = await application.Services.GetRequiredService<IAccessTokenSource>().GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<AccessTokenResult.TemporarilyUnavailable>(result);
        Assert.Equal(4, _tokenEndpoint.RequestCount);
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal("connected", connection.GetProperty("state").GetString());
        Assert.Equal(SeededRefreshToken, StoredRefreshToken(application));
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout, null, null, 4)]
    [InlineData(HttpStatusCode.Forbidden, null, null, 1)]
    [InlineData(HttpStatusCode.NotFound, null, null, 1)]
    [InlineData(HttpStatusCode.Forbidden, "text/html", "<html><body>Blocked by a synthetic filter</body></html>", 1)]
    [InlineData(HttpStatusCode.BadRequest, "application/json", "{ not json", 1)]
    [InlineData(HttpStatusCode.Unauthorized, "application/json", "{\"message\":\"synthetic proxy refusal\"}", 1)]
    public async Task GetAccessTokenAsync_FailureWithoutAnOAuthErrorBody_IsTemporarilyUnavailableAndStaysConnected(HttpStatusCode statusCode, string? mediaType, string? body, int answers)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application);
        for (var i = 0; i < answers; i++)
        {
            if (body is null)
            {
                _tokenEndpoint.AnswerNext(statusCode);
            }
            else
            {
                _tokenEndpoint.AnswerNextWithBody(statusCode, mediaType!, body);
            }
        }

        // Act
        var result = await application.Services.GetRequiredService<IAccessTokenSource>().GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<AccessTokenResult.TemporarilyUnavailable>(result);
        Assert.Equal(answers, _tokenEndpoint.RequestCount);
        Assert.Equal("connected", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
        Assert.Equal(SeededRefreshToken, StoredRefreshToken(application));
    }

    [Theory]
    [InlineData("invalid_grant", ReauthorizationReason.GrantRejected)]
    [InlineData("interaction_required", ReauthorizationReason.GrantRejected)]
    [InlineData("admin_policy_enforced", ReauthorizationReason.PolicyBlocked)]
    [InlineData("invalid_client", ReauthorizationReason.ClientRejected)]
    [InlineData("synthetic_unknown_error", ReauthorizationReason.GrantRejected)]
    public async Task GetAccessTokenAsync_PermanentFailure_ReturnsTheReasonAndSetsTheConnectionAside(string error, ReauthorizationReason reason)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application);
        _tokenEndpoint.AnswerNext(HttpStatusCode.BadRequest, error);

        // Act
        var result = await application.Services.GetRequiredService<IAccessTokenSource>().GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        // Since S-015 the connection is set aside; the stored refresh token stays for the re-authorization to replace.
        Assert.Equal(reason, Assert.IsType<AccessTokenResult.ReauthorizationRequired>(result).Reason);
        Assert.Equal(1, _tokenEndpoint.RequestCount);
        Assert.Equal("reauthorizationRequired", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
        Assert.Equal(SeededRefreshToken, StoredRefreshToken(application));
    }

    [Fact]
    public async Task GetAccessTokenAsync_RefreshWithoutARequiredScope_IsAScopeMissingFailureAndStoresNothing()
    {
        // Arrange
        using var application = Application();
        var connectionId = await SeedAsync(application);
        _tokenEndpoint.GrantedScopes = ["openid"];

        // Act
        var result = await application.Services.GetRequiredService<IAccessTokenSource>().GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(ReauthorizationReason.ScopeMissing, Assert.IsType<AccessTokenResult.ReauthorizationRequired>(result).Reason);
        Assert.Equal(SeededRefreshToken, StoredRefreshToken(application));
    }

    [Fact]
    public async Task GetAccessTokenAsync_ConnectionThatNeedsReauthorization_SendsNoTokenRequest()
    {
        // Arrange
        using var application = Application();
        var connectionId = await ConnectionSeed.ConnectedAsync(application, Label, SeededRefreshToken, SeededSecret, ReauthorizationReason.GrantRejected);
        _tokenEndpoint.KnowRefreshToken(SeededRefreshToken, ClientId, SeededSecret, [SyntheticAuthorizationProfile.RequiredScope]);

        // Act
        var result = await application.Services.GetRequiredService<IAccessTokenSource>().GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
        var unknown = await application.Services.GetRequiredService<IAccessTokenSource>().GetAccessTokenAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(ReauthorizationReason.GrantRejected, Assert.IsType<AccessTokenResult.ReauthorizationRequired>(result).Reason);
        Assert.IsType<AccessTokenResult.NotConnected>(unknown);
        Assert.Equal(0, _tokenEndpoint.RequestCount);
    }

    [Fact]
    public async Task GetAccessTokenAsync_AfterARestartAndAfterMovingDataAndKeys_RefreshesFromTheStoredTokenWithoutSigningInAgain()
    {
        // Arrange
        Guid connectionId;
        using (var first = Application())
        {
            using var browser = await Browser.WithOwnerAsync(first);
            connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
            (await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId)).Redirect.Dispose();
        }

        // Act
        AccessTokenResult afterRestart;
        using (var restarted = Application())
        {
            afterRestart = await restarted.Services.GetRequiredService<IAccessTokenSource>().GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
        }

        using var moved = new TestDirectory();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        CopyDirectory(_directory.DataDirectory, moved.DataDirectory);
        CopyDirectory(_directory.KeysDirectory, moved.KeysDirectory);
        using var elsewhere = new CretFlowApplication(moved).WithSyntheticProfiles().WithTokenEndpoint(_tokenEndpoint).WithTimeProvider(_clock);
        var afterMove = await elsewhere.Services.GetRequiredService<IAccessTokenSource>().GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<AccessTokenResult.Issued>(afterRestart);
        Assert.IsType<AccessTokenResult.Issued>(afterMove);
        var refreshes = _tokenEndpoint.Requests.Where(request => request.GrantType == "refresh_token").ToList();
        Assert.Equal(["synthetic-refresh-token-2", "synthetic-refresh-token-4"], refreshes.Select(request => request.Form["refresh_token"]));
    }

    [Fact]
    public async Task GetFreshAccessTokenAsync_RefusedTokenIsTheCachedOne_RefreshesOnceAndGivesANewToken()
    {
        // Arrange
        using var application = Application();
        var connectionId = await SeedAsync(application);
        var source = application.Services.GetRequiredService<IAccessTokenSource>();
        var refused = Assert.IsType<AccessTokenResult.Issued>(await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));

        // Act
        var fresh = await source.GetFreshAccessTokenAsync(connectionId, refused.AccessToken, TestContext.Current.CancellationToken);
        var afterwards = await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        var freshToken = Assert.IsType<AccessTokenResult.Issued>(fresh).AccessToken;
        Assert.NotEqual(refused.AccessToken, freshToken);
        Assert.Equal(freshToken, Assert.IsType<AccessTokenResult.Issued>(afterwards).AccessToken);
        Assert.Equal(2, _tokenEndpoint.RequestCount);
    }

    [Fact]
    public async Task GetFreshAccessTokenAsync_CacheHoldsANewerTokenThanTheRefusedOne_GivesItWithoutARefresh()
    {
        // Arrange
        using var application = Application();
        var connectionId = await SeedAsync(application);
        var source = application.Services.GetRequiredService<IAccessTokenSource>();
        var refused = Assert.IsType<AccessTokenResult.Issued>(await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        var newer = Assert.IsType<AccessTokenResult.Issued>(await source.GetFreshAccessTokenAsync(connectionId, refused.AccessToken, TestContext.Current.CancellationToken));

        // Act
        // A second caller that was refused the same old token asks only now.
        var late = await source.GetFreshAccessTokenAsync(connectionId, refused.AccessToken, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(newer.AccessToken, Assert.IsType<AccessTokenResult.Issued>(late).AccessToken);
        Assert.Equal(2, _tokenEndpoint.RequestCount);
    }

    [Fact]
    public async Task GetFreshAccessTokenAsync_TwoCallersRefusedTheSameTokenAtTheSameMoment_CauseOneRefresh()
    {
        // Arrange
        using var application = Application();
        var connectionId = await SeedAsync(application);
        var source = application.Services.GetRequiredService<IAccessTokenSource>();
        var refused = Assert.IsType<AccessTokenResult.Issued>(await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tokenEndpoint.Gate = gate;

        // Act
        var first = source.GetFreshAccessTokenAsync(connectionId, refused.AccessToken, TestContext.Current.CancellationToken);
        await Eventually.WaitUntilAsync("the refresh at the token endpoint", () => _tokenEndpoint.RequestCount == 2);
        var second = source.GetFreshAccessTokenAsync(connectionId, refused.AccessToken, TestContext.Current.CancellationToken);
        gate.SetResult();
        var results = await Task.WhenAll(first, second);

        // Assert
        Assert.Equal(2, _tokenEndpoint.RequestCount);
        Assert.Equal(Assert.IsType<AccessTokenResult.Issued>(results[0]).AccessToken, Assert.IsType<AccessTokenResult.Issued>(results[1]).AccessToken);
        Assert.NotEqual(refused.AccessToken, Assert.IsType<AccessTokenResult.Issued>(results[0]).AccessToken);
    }

    [Fact]
    public async Task GetFreshAccessTokenAsync_RefreshThatFailsForGood_SetsTheConnectionAsideAsAnOrdinaryRefreshDoes()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application);
        var source = application.Services.GetRequiredService<IAccessTokenSource>();
        var refused = Assert.IsType<AccessTokenResult.Issued>(await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        _tokenEndpoint.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");

        // Act
        var result = await source.GetFreshAccessTokenAsync(connectionId, refused.AccessToken, TestContext.Current.CancellationToken);
        var next = await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(ReauthorizationReason.GrantRejected, Assert.IsType<AccessTokenResult.ReauthorizationRequired>(result).Reason);
        Assert.IsType<AccessTokenResult.ReauthorizationRequired>(next);
        Assert.Equal(2, _tokenEndpoint.RequestCount);
        Assert.Equal("reauthorizationRequired", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    private async Task<Guid> SeedAsync(CretFlowApplication application)
    {
        var connectionId = await ConnectionSeed.ConnectedAsync(application, Label, SeededRefreshToken, SeededSecret);
        _tokenEndpoint.KnowRefreshToken(SeededRefreshToken, ClientId, SeededSecret, [SyntheticAuthorizationProfile.RequiredScope]);
        return connectionId;
    }

    private string StoredRefreshToken(CretFlowApplication application) =>
        ConnectionSeed.Unprotect(application, CredentialKind.RefreshToken, ConnectionSeed.StoredValues(_directory, Label).RefreshToken!);

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }
    }

    private CretFlowApplication Application() =>
        new CretFlowApplication(_directory)
            .WithSyntheticProfiles()
            .WithTokenEndpoint(_tokenEndpoint)
            .WithTimeProvider(_clock)
            .WithServices(services => services.AddScoped<IUnitOfWork>(provider => new SwitchableUnitOfWork(provider.GetRequiredService<CretFlowDbContext>(), _saves)));

    private sealed class SaveSwitch
    {
        public bool FailNext { get; set; }
    }

    // A save that fails once when asked, as a crash right after the token response would.
    private sealed class SwitchableUnitOfWork(IUnitOfWork database, SaveSwitch saves) : IUnitOfWork
    {
        private readonly IUnitOfWork _database = database;
        private readonly SaveSwitch _saves = saves;

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            if (_saves.FailNext)
            {
                _saves.FailNext = false;
                throw new InvalidOperationException("The synthetic save failure.");
            }

            return _database.SaveChangesAsync(cancellationToken);
        }

        public void DiscardChanges() => _database.DiscardChanges();
    }
}

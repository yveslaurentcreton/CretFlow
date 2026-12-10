using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CretFlow.Api.Attention;
using CretFlow.Api.Connections;
using CretFlow.Connectors.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// Connection attention items through the edge (REQ-010, REQ-011, REQ-048, REQ-005): one item per condition, raised in
// the save that sets the connection aside and resolved in the one that connects it again, listed open or resolved.
public sealed class AttentionTests : IDisposable
{
    private const string Label = "Contoso";
    private const string ClientId = "client-of-contoso";
    private const string SeededRefreshToken = "synthetic-refresh-token-seeded";
    private const string SeededSecret = "synthetic-client-secret-6";
    private const string TransitionMessage = "needs re-authorization: its refresh failed for good";

    private readonly TestDirectory _directory = new();
    private readonly FakeTokenEndpoint _tokenEndpoint = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));

    public void Dispose() => _directory.Dispose();

    // REQ-010, first scenario, connection side.
    [Fact]
    public async Task Refresh_InvalidGrant_SetsTheConnectionAsideWithOneItemThatOffersReauthorization()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application);
        _tokenEndpoint.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");

        // Act
        var result = await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
        var items = await ItemsAsync(browser);

        // Assert
        Assert.Equal(ReauthorizationReason.GrantRejected, Assert.IsType<AccessTokenResult.ReauthorizationRequired>(result).Reason);
        var item = Assert.Single(items);
        Assert.Equal(AttentionKinds.ConnectionReauthorizationRequired, item.GetProperty("kind").GetString());
        Assert.Equal("connection", item.GetProperty("subject").GetProperty("kind").GetString());
        Assert.Equal(connectionId, item.GetProperty("subject").GetProperty("id").GetGuid());
        Assert.Equal(Label, item.GetProperty("subject").GetProperty("label").GetString());
        Assert.Equal("grantRejected", item.GetProperty("details").GetProperty("reason").GetString());
        Assert.Equal("invalid_grant", item.GetProperty("details").GetProperty("providerCode").GetString());
        Assert.False(item.GetProperty("details").GetProperty("testingHint").GetBoolean());
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, item.GetProperty("firstSeenAt").GetDateTime().ToUniversalTime());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("resolvedAt").ValueKind);
        Assert.Equal("reauthorize", item.GetProperty("action").GetProperty("kind").GetString());
        Assert.Equal(connectionId, item.GetProperty("action").GetProperty("connectionId").GetGuid());
    }

    // REQ-010, second scenario: no token request for an hour, one log line for the transition and none per request.
    // Only the requests may log in that hour: no hosted service runs on its own schedule beside them.
    [Fact]
    public async Task AfterTheConnectionWasSetAside_120RequestsOverAnHour_ReachTheTokenEndpointZeroTimes()
    {
        // Arrange
        using var application = Application().WithoutPeriodicServices();
        var connectionId = await SeedAsync(application);
        _tokenEndpoint.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");
        Assert.IsType<AccessTokenResult.ReauthorizationRequired>(await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        var requestsBefore = _tokenEndpoint.RequestCount;
        var logsBefore = application.Logs.Entries.Count;

        // Act
        var results = new List<AccessTokenResult>();
        for (var i = 0; i < 120; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(30));
            results.Add(await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        }

        // Assert
        Assert.All(results, result => Assert.Equal(ReauthorizationReason.GrantRejected, Assert.IsType<AccessTokenResult.ReauthorizationRequired>(result).Reason));
        Assert.Equal(1, requestsBefore);
        Assert.Equal(requestsBefore, _tokenEndpoint.RequestCount);
        var entries = application.Logs.Entries;
        Assert.Single(entries, entry => entry.Message.Contains(TransitionMessage, StringComparison.Ordinal));
        var afterwards = entries.Skip(logsBefore).Where(entry => entry.Category.StartsWith("CretFlow", StringComparison.Ordinal) || entry.Category.StartsWith("System.Net.Http", StringComparison.Ordinal)).ToList();
        Assert.Empty(afterwards);
    }

    // REQ-048, second and first scenarios: one item after 100 failed requests, with first and last seen; two token
    // consumers of one connection still give one item.
    [Fact]
    public async Task ConditionThatPersistsOver100RequestsOfTwoConsumers_IsOneItemWithFirstAndLastSeen()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application);
        _tokenEndpoint.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");
        var firstSeen = _clock.GetUtcNow().UtcDateTime;

        // Act
        for (var i = 0; i < 50; i++)
        {
            var first = Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
            var second = Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
            Assert.All(await Task.WhenAll(first, second), result => Assert.IsType<AccessTokenResult.ReauthorizationRequired>(result));
            _clock.Advance(TimeSpan.FromMinutes(1));
        }

        var lastRequest = _clock.GetUtcNow().UtcDateTime - TimeSpan.FromMinutes(1);
        var items = await ItemsAsync(browser);

        // Assert
        var item = Assert.Single(items);
        Assert.Equal(firstSeen, item.GetProperty("firstSeenAt").GetDateTime().ToUniversalTime());
        Assert.Equal(lastRequest, item.GetProperty("lastSeenAt").GetDateTime().ToUniversalTime());
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM AttentionItems"));
        Assert.Equal(1, _tokenEndpoint.RequestCount);
    }

    // REQ-011, first scenario, connection side; REQ-048, third scenario.
    [Fact]
    public async Task Reauthorization_WithTheSameAccount_ConnectsResolvesTheItemAndStoresTheNewRefreshToken()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await AuthorizedThroughTheEdgeAsync(browser);
        _clock.Advance(TimeSpan.FromHours(1));
        _tokenEndpoint.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");
        Assert.IsType<AccessTokenResult.ReauthorizationRequired>(await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        _clock.Advance(TimeSpan.FromMinutes(10));

        // Act
        var (reauthorization, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
        redirect.Dispose();
        var open = await ItemsAsync(browser);
        var resolved = await ItemsAsync(browser, "resolved");
        var token = await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("completed", (await OAuthFlow.OutcomeAsync(browser, connectionId, reauthorization.AuthorizationId)).GetProperty("status").GetString());
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal("connected", connection.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, connection.GetProperty("reason").ValueKind);
        Assert.Empty(open);
        var item = Assert.Single(resolved);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime, item.GetProperty("resolvedAt").GetDateTime().ToUniversalTime());
        Assert.Equal("synthetic-refresh-token-5", StoredRefreshToken(application, "Contoso"));
        Assert.IsType<AccessTokenResult.Issued>(token);
    }

    // REQ-011, second scenario.
    [Fact]
    public async Task Reauthorization_WithAnotherAccount_IsRefusedKeepsTheOldTokenAndTheItem()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await AuthorizedThroughTheEdgeAsync(browser);
        _clock.Advance(TimeSpan.FromHours(1));
        _tokenEndpoint.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");
        Assert.IsType<AccessTokenResult.ReauthorizationRequired>(await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        var storedBefore = ConnectionSeed.StoredValues(_directory, "Contoso").RefreshToken;

        // Act
        var started = await OAuthFlow.StartAsync(browser, connectionId);
        var code = _tokenEndpoint.SignIn(started.AuthorizationUrl, "synthetic-account-2");
        (await OAuthFlow.CallbackAsync(browser, OAuthFlow.Query(code, started.State))).Dispose();

        // Assert
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        Assert.Equal("accountMismatch", outcome.GetProperty("reason").GetString());
        Assert.Equal(storedBefore, ConnectionSeed.StoredValues(_directory, "Contoso").RefreshToken);
        Assert.Equal("reauthorizationRequired", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
        Assert.Single(await ItemsAsync(browser));
        Assert.Empty(await ItemsAsync(browser, "resolved"));
    }

    // REQ-005, third scenario.
    [Theory]
    [InlineData(7, true)]
    [InlineData(6, true)]
    [InlineData(8, true)]
    [InlineData(3, false)]
    [InlineData(9, false)]
    public async Task GoogleInvalidGrant_DaysAfterTheConsent_CarriesTheTestingHintOnlySixToEightDaysAfter(int days, bool hint)
    {
        // Arrange
        _clock.SetUtcNow(new DateTimeOffset(ConnectionSeed.ConsentedAt) + TimeSpan.FromDays(days) + TimeSpan.FromHours(3));
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectionSeed.ConnectedAsync(application, "Northwind Traders", SeededRefreshToken, SeededSecret, provider: ProviderKeys.Google);
        _tokenEndpoint.KnowRefreshToken(SeededRefreshToken, "client-of-northwind traders", SeededSecret, [SyntheticAuthorizationProfile.RequiredScope]);
        _tokenEndpoint.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");

        // Act
        Assert.IsType<AccessTokenResult.ReauthorizationRequired>(await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        var item = Assert.Single(await ItemsAsync(browser));

        // Assert
        Assert.Equal(hint, item.GetProperty("details").GetProperty("testingHint").GetBoolean());
        Assert.Equal("grantRejected", item.GetProperty("details").GetProperty("reason").GetString());
    }

    [Fact]
    public async Task MicrosoftInvalidGrantSevenDaysAfterTheConsent_CarriesNoTestingHint()
    {
        // Arrange
        _clock.SetUtcNow(new DateTimeOffset(ConnectionSeed.ConsentedAt) + TimeSpan.FromDays(7));
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application);
        _tokenEndpoint.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");

        // Act
        Assert.IsType<AccessTokenResult.ReauthorizationRequired>(await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));

        // Assert
        Assert.False(Assert.Single(await ItemsAsync(browser)).GetProperty("details").GetProperty("testingHint").GetBoolean());
    }

    [Fact]
    public async Task Removal_ConnectionWithAnOpenItem_ResolvesItInTheSameSave()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application);
        _tokenEndpoint.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");
        Assert.IsType<AccessTokenResult.ReauthorizationRequired>(await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));

        // Act
        var status = await browser.StatusAsync(HttpMethod.Delete, $"/api/connections/{connectionId}");

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Empty(await ItemsAsync(browser));
        var resolved = Assert.Single(await ItemsAsync(browser, "resolved"));
        Assert.Equal(JsonValueKind.Null, resolved.GetProperty("subject").GetProperty("label").ValueKind);
    }

    [Fact]
    public async Task ResolvedItems_AreListedFor30DaysAndDeletedByTheDailyCleanUp()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await SeedAsync(application);
        _tokenEndpoint.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");
        Assert.IsType<AccessTokenResult.ReauthorizationRequired>(await Source(application).GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.NoContent, await browser.StatusAsync(HttpMethod.Delete, $"/api/connections/{connectionId}"));

        // Act: a session lasts 14 days, so a new one reads the list each time.
        _clock.Advance(TimeSpan.FromDays(29));
        using var laterBrowser = await SignedInAsync(application);
        var after29Days = await ItemsAsync(laterBrowser, "resolved");
        _clock.Advance(TimeSpan.FromDays(2));
        await Eventually.WaitUntilAsync(
            "the daily clean-up of resolved items",
            () => Convert.ToInt64(SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM AttentionItems"), System.Globalization.CultureInfo.InvariantCulture) == 0);
        using var lastBrowser = await SignedInAsync(application);
        var after31Days = await ItemsAsync(lastBrowser, "resolved");

        // Assert
        Assert.Single(after29Days);
        Assert.Empty(after31Days);
    }

    [Fact]
    public async Task List_StateThatIsNeitherOpenNorResolved_IsRefusedAndWithoutASessionUnauthorized()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        using var anonymous = new Browser(application);

        // Act
        var invalid = await browser.StatusAsync(HttpMethod.Get, "/api/attention?state=all");
        var withoutSession = await anonymous.StatusAsync(HttpMethod.Get, "/api/attention");
        var empty = await ItemsAsync(browser);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, invalid);
        Assert.Equal(HttpStatusCode.Unauthorized, withoutSession);
        Assert.Empty(empty);
    }

    internal static async Task<List<JsonElement>> ItemsAsync(Browser browser, string state = "open")
    {
        using var response = await browser.SendAsync(HttpMethod.Get, $"/api/attention?state={state}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        return [.. body.GetProperty("items").EnumerateArray()];
    }

    private static async Task<Browser> SignedInAsync(CretFlowApplication application)
    {
        var browser = new Browser(application);
        Assert.Equal(HttpStatusCode.NoContent, await browser.SignInAsync());
        return browser;
    }

    private static IAccessTokenSource Source(CretFlowApplication application) => application.Services.GetRequiredService<IAccessTokenSource>();

    private async Task<Guid> SeedAsync(CretFlowApplication application)
    {
        var connectionId = await ConnectionSeed.ConnectedAsync(application, Label, SeededRefreshToken, SeededSecret);
        _tokenEndpoint.KnowRefreshToken(SeededRefreshToken, ClientId, SeededSecret, [SyntheticAuthorizationProfile.RequiredScope]);
        return connectionId;
    }

    private async Task<Guid> AuthorizedThroughTheEdgeAsync(Browser browser)
    {
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
        (await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId)).Redirect.Dispose();
        return connectionId;
    }

    private string StoredRefreshToken(CretFlowApplication application, string label) =>
        ConnectionSeed.Unprotect(application, CredentialKind.RefreshToken, ConnectionSeed.StoredValues(_directory, label).RefreshToken!);

    private CretFlowApplication Application() =>
        new CretFlowApplication(_directory)
            .WithSyntheticProfiles()
            .WithTokenEndpoint(_tokenEndpoint)
            .WithTimeProvider(_clock);
}

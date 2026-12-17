using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Google;
using CretFlow.Connectors.Microsoft365;
using CretFlow.Connectors.Tests;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// Google connections through the edge with the connector's own profile, against a fake of Google's token endpoint
// that issues id_tokens for a configurable subject, audience and issuer (REQ-005, REQ-007, REQ-008, REQ-013, and the
// rules of the S-010 security review).
public sealed class GoogleAuthorizationTests : IDisposable
{
    internal const string ClientId = "client-1.apps.googleusercontent.com";
    internal const string Subject = "synthetic-subject-1";
    internal const string AccountName = "alex@example.com";
    internal const string CreatedScope = "https://www.googleapis.com/auth/calendar.app.created openid email";
    private const string OtherSubject = "synthetic-subject-2";
    private const string OwnedScope = "https://www.googleapis.com/auth/calendar.events.owned https://www.googleapis.com/auth/calendar.calendarlist.readonly openid email";
    private const string LocalhostRedirect = "http://localhost/cretflow/oauth/callback";

    private readonly TestDirectory _directory = new();
    private readonly FakeTokenEndpoint _tokenEndpoint = Google();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Authorize_CreatedAccess_IsConnectedShowingTheEmailFromTheIdToken()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateAsync(browser, _tokenEndpoint);

        // Act
        var started = await OAuthFlow.StartAsync(browser, connectionId, new { redirectChoice = "localhost" });
        var code = _tokenEndpoint.SignIn(started.AuthorizationUrl);
        using var redirect = await OAuthFlow.CallbackAsync(browser, OAuthFlow.Query(code, started.State), "/cretflow/oauth/callback");

        // Assert
        Assert.Equal("https://accounts.google.com/o/oauth2/v2/auth", started.AuthorizationUrl.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(started.AuthorizationUrl.Query);
        Assert.Equal(
            ["access_type", "client_id", "code_challenge", "code_challenge_method", "prompt", "redirect_uri", "response_type", "scope", "state"],
            query.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(ClientId, query["client_id"]);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal(CreatedScope, query["scope"]);
        Assert.Equal("offline", query["access_type"]);
        Assert.Equal("consent", query["prompt"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal(LocalhostRedirect, query["redirect_uri"]);
        Assert.Equal(LocalhostRedirect, started.Response.GetProperty("redirectUri").GetString());
        Assert.Equal("pasteBack", started.Response.GetProperty("completion").GetString());
        Assert.Equal(OAuthFlow.ConnectionPage(connectionId, started.AuthorizationId), redirect.Headers.Location?.AbsoluteUri);
        var redemption = Assert.Single(_tokenEndpoint.Requests);
        Assert.Equal("https://oauth2.googleapis.com/token", redemption.Address.AbsoluteUri);
        Assert.Equal(OAuthFlow.ClientSecret, redemption.Form["client_secret"]);
        Assert.True(redemption.Form.ContainsKey("code_verifier"));
        Assert.False(redemption.Form.ContainsKey("scope"));
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal("connected", connection.GetProperty("state").GetString());
        Assert.Equal(AccountName, connection.GetProperty("accountName").GetString());
        Assert.Equal(
            ["email", "https://www.googleapis.com/auth/calendar.app.created", "openid"],
            connection.GetProperty("grantedScopes").EnumerateArray().Select(scope => scope.GetString()));
    }

    [Fact]
    public async Task Authorize_PublicRedirectOnAPublicDomain_CompletesAutomaticallyAndAsksTheOwnedScopes()
    {
        // Arrange
        using var application = Application().WithSetting("CRETFLOW_PUBLIC_URL", "https://cretflow.example.com/");
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateAsync(browser, _tokenEndpoint, calendarAccess: "owned", redirectChoice: "public");

        // Act
        var (started, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
        redirect.Dispose();

        // Assert
        var query = QueryHelpers.ParseQuery(started.AuthorizationUrl.Query);
        Assert.Equal(OwnedScope, query["scope"]);
        Assert.Equal("offline", query["access_type"]);
        Assert.Equal("consent", query["prompt"]);
        Assert.Equal("https://cretflow.example.com/oauth/callback", query["redirect_uri"]);
        Assert.Equal("automatic", started.Response.GetProperty("completion").GetString());
        Assert.Equal($"https://cretflow.example.com/connections/{connectionId}?authorization={started.AuthorizationId}", redirect.Headers.Location?.AbsoluteUri);
        Assert.Equal("connected", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task PublicUrlOnHomeArpa_SetupFactsAndCreate_RefuseThePublicRedirectAndOfferTheLocalhostUri()
    {
        // Arrange
        using var application = Application().WithSetting("CRETFLOW_PUBLIC_URL", "https://cretflow.home.arpa");
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        var facts = await SetupFactsAsync(browser);
        using var response = await browser.SendAsync(HttpMethod.Post, "/api/connections", Connection(redirectChoice: "public"));

        // Assert
        var redirects = facts.GetProperty("redirects").EnumerateArray().ToDictionary(redirect => redirect.GetProperty("name").GetString()!);
        Assert.False(redirects["public"].GetProperty("allowed").GetBoolean());
        var reason = redirects["public"].GetProperty("notAllowedReason").GetString()!;
        Assert.Contains("cretflow.home.arpa", reason, StringComparison.Ordinal);
        Assert.DoesNotContain(LocalhostRedirect, reason, StringComparison.Ordinal);
        Assert.True(redirects["localhost"].GetProperty("allowed").GetBoolean());
        Assert.Equal(LocalhostRedirect, redirects["localhost"].GetProperty("redirectUri").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var message = Single(await ErrorsAsync(response), "providerSettings.redirectChoice");
        Assert.StartsWith(reason, message, StringComparison.Ordinal);
        Assert.Contains(LocalhostRedirect, message, StringComparison.Ordinal);
        Assert.Equal(0, _tokenEndpoint.RequestCount);
    }

    [Fact]
    public async Task SetupFacts_DefaultPublicUrl_NameTheClientTypeAndThePermissionsOfEachCalendarAccess()
    {
        // Arrange
        using var application = Application().WithSetting("CRETFLOW_PUBLIC_URL", "https://cretflow.example.com/");
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        var facts = await SetupFactsAsync(browser);

        // Assert
        Assert.Equal("Web application", facts.GetProperty("clientType").GetString());
        var redirects = facts.GetProperty("redirects").EnumerateArray().ToDictionary(redirect => redirect.GetProperty("name").GetString()!);
        Assert.True(redirects["public"].GetProperty("allowed").GetBoolean());
        Assert.Equal("https://cretflow.example.com/oauth/callback", redirects["public"].GetProperty("redirectUri").GetString());
        Assert.Equal("automatic", redirects["public"].GetProperty("completion").GetString());
        var accesses = facts.GetProperty("calendarAccesses").EnumerateArray()
            .ToDictionary(access => access.GetProperty("name").GetString()!, access => access.GetProperty("permissions").EnumerateArray().ToList());
        Assert.Equal(CreatedScope.Split(' '), accesses["created"].Select(permission => permission.GetProperty("scope").GetString()));
        Assert.Equal(OwnedScope.Split(' '), accesses["owned"].Select(permission => permission.GetProperty("scope").GetString()));
        Assert.All(accesses.Values.SelectMany(permissions => permissions), permission => Assert.False(string.IsNullOrWhiteSpace(permission.GetProperty("meaning").GetString())));
        using var visitor = new Browser(application);
        Assert.Equal(HttpStatusCode.Unauthorized, await visitor.StatusAsync(HttpMethod.Get, "/api/connections/setup/google"));
    }

    [Fact]
    public async Task Create_GoogleClientOrMicrosoftWebRegistrationWithoutSecret_IsRefusedWithOneMessageOnTheSecretTheProfiles()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var microsoftWeb = new
        {
            label = "Fabrikam",
            provider = "microsoft365",
            providerSettings = new { clientId = "00000000-0000-0000-0000-00000000000a", tenantId = "00000000-0000-0000-0000-000000000001", shape = "web", redirectChoice = "public" },
        };

        // Act
        using var google = await browser.SendAsync(HttpMethod.Post, "/api/connections", Connection(secret: null));
        using var microsoft = await browser.SendAsync(HttpMethod.Post, "/api/connections", microsoftWeb);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, google.StatusCode);
        Assert.StartsWith("A Google OAuth client of type Web application has a client secret", Single(await ErrorsAsync(google), "secret"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, microsoft.StatusCode);
        Assert.StartsWith("The Web platform requires a client secret", Single(await ErrorsAsync(microsoft), "secret"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Completion_ResponseWithoutCalendarAppCreated_DoesNotCompleteAndNamesThePermission()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateAsync(browser, _tokenEndpoint);
        _tokenEndpoint.GrantedScopes = ["openid", GoogleScopes.UserInfoEmail];

        // Act
        var (started, redirect) = await AuthorizeAsync(browser, connectionId);
        redirect.Dispose();

        // Assert
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        Assert.Equal("failed", outcome.GetProperty("status").GetString());
        Assert.Equal("scopeMissing", outcome.GetProperty("reason").GetString());
        Assert.Equal("calendar.app.created", outcome.GetProperty("detail").GetString());
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal("pending", connection.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, connection.GetProperty("accountName").ValueKind);
    }

    [Theory]
    [InlineData("client-2.apps.googleusercontent.com", SyntheticIdToken.GoogleIssuer)]
    [InlineData(ClientId, "https://accounts.google.com.example")]
    public async Task Completion_IdTokenForAnotherClientOrFromAnotherIssuer_IsRefusedAsARejectedAccount(string audience, string issuer)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateAsync(browser, _tokenEndpoint);
        _tokenEndpoint.IdTokens = (_, accountKey) => SyntheticIdToken.Google(accountKey, audience, AccountName, issuer);

        // Act
        var (started, redirect) = await AuthorizeAsync(browser, connectionId);
        redirect.Dispose();

        // Assert: what to do is Google's, and names no tenant (S-053).
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        Assert.Equal("accountRejected", outcome.GetProperty("reason").GetString());
        var action = outcome.GetProperty("action").GetString();
        Assert.Equal(new GoogleAuthorizationProfile().AccountRejectedAction, action);
        Assert.DoesNotContain("tenant", action, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("pending", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    // S-053: the action for an account the connection cannot use is worked out from the connection's provider each time
    // the outcome is read, and stored nowhere, so a refusal recorded by an earlier version reads with the action of today.
    [Fact]
    public async Task Completion_IdTokenForAnotherClient_StoresTheReasonButNothingOfTheAction()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateAsync(browser, _tokenEndpoint);
        _tokenEndpoint.IdTokens = (_, accountKey) => SyntheticIdToken.Google(accountKey, "client-2.apps.googleusercontent.com", AccountName, SyntheticIdToken.GoogleIssuer);
        var (started, redirect) = await AuthorizeAsync(browser, connectionId);
        redirect.Dispose();

        // Act
        var action = (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetProperty("action").GetString()!;
        var files = DataFiles.Read(_directory, "cretflow.db*", SearchOption.TopDirectoryOnly);

        // Assert
        Assert.Equal("AccountRejected", SqliteFile.Scalar(_directory.DatabasePath, "SELECT FailureReason FROM PendingAuthorizations"));
        Assert.Contains(files, file => Holds(file.Content, "issued for another client"));
        foreach (var text in new[] { action, new Microsoft365AuthorizationProfile().AccountRejectedAction })
        {
            Assert.All(files, file => Assert.False(Holds(file.Content, text), $"{file.Name} holds the action \"{text}\"."));
        }
    }

    // S-053: a redemption without a refresh token is refused, and what to do is Google's: a Google connection has no app
    // registration to check.
    [Fact]
    public async Task Completion_RedemptionWithoutARefreshToken_IsRefusedWithTheActionForGoogle()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateAsync(browser, _tokenEndpoint);
        var idToken = SyntheticIdToken.Google(Subject, ClientId, AccountName);
        _tokenEndpoint.AnswerNextWithBody(
            HttpStatusCode.OK,
            "application/json",
            JsonSerializer.Serialize(new { access_token = "synthetic-access-token-1", token_type = "Bearer", expires_in = 3600, scope = CreatedScope, id_token = idToken }));

        // Act
        var (started, redirect) = await AuthorizeAsync(browser, connectionId);
        redirect.Dispose();

        // Assert
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        Assert.Equal("refreshTokenMissing", outcome.GetProperty("reason").GetString());
        var action = outcome.GetProperty("action").GetString();
        Assert.DoesNotContain("app registration", action, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(new GoogleAuthorizationProfile().RefreshTokenMissingAction, action);
        Assert.Equal("pending", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task Reauthorization_SameEmailWithAnotherSubject_IsRefusedAsAnotherAccountAndAsksOfflineAccessWithConsentAgain()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateAsync(browser, _tokenEndpoint);
        (await AuthorizeAsync(browser, connectionId)).Redirect.Dispose();
        var before = ConnectionSeed.StoredValues(_directory, "Contoso");
        _tokenEndpoint.AccountKey = OtherSubject;

        // Act
        var (started, redirect) = await AuthorizeAsync(browser, connectionId);
        redirect.Dispose();

        // Assert
        var query = QueryHelpers.ParseQuery(started.AuthorizationUrl.Query);
        Assert.Equal(AccountName, query["login_hint"]);
        Assert.Equal("offline", query["access_type"]);
        Assert.Equal("consent", query["prompt"]);
        Assert.Equal("accountMismatch", (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetProperty("reason").GetString());
        Assert.Equal(before, ConnectionSeed.StoredValues(_directory, "Contoso"));
    }

    [Fact]
    public async Task Refresh_IdTokenOfTheSameOrAnotherSubject_IsAcceptedOrRequiresReauthorization()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var source = application.Services.GetRequiredService<IAccessTokenSource>();
        var connectionId = await CreateAsync(browser, _tokenEndpoint);
        (await AuthorizeAsync(browser, connectionId)).Redirect.Dispose();
        _tokenEndpoint.IssuesIdTokenOnRefresh = true;
        var subject = Subject;
        _tokenEndpoint.IdTokens = (clientId, _) => SyntheticIdToken.Google(subject, clientId, AccountName);

        // Act
        _clock.Advance(TimeSpan.FromHours(1));
        var sameAccount = await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
        subject = OtherSubject;
        _clock.Advance(TimeSpan.FromHours(1));
        var otherAccount = await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<AccessTokenResult.Issued>(sameAccount);
        Assert.Equal(ReauthorizationReason.GrantRejected, Assert.IsType<AccessTokenResult.ReauthorizationRequired>(otherAccount).Reason);
        Assert.All(_tokenEndpoint.Requests.Skip(1), request => Assert.Equal("refresh_token", request.GrantType));
    }

    [Fact]
    public async Task Refresh_WithAndWithoutRefreshTokenExpiresIn_UpdatesTheGrantExpiryOrLeavesIt()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var source = application.Services.GetRequiredService<IAccessTokenSource>();
        var connectionId = await CreateAsync(browser, _tokenEndpoint);
        _tokenEndpoint.RefreshTokenLifetime = TimeSpan.FromDays(7);
        (await AuthorizeAsync(browser, connectionId)).Redirect.Dispose();
        var afterConsent = GrantExpiresAt(await OAuthFlow.ConnectionAsync(browser, connectionId));

        // Act
        _clock.Advance(TimeSpan.FromHours(1));
        _tokenEndpoint.RefreshTokenLifetime = TimeSpan.FromDays(6);
        var refreshedWith = await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
        var afterRefreshWith = GrantExpiresAt(await OAuthFlow.ConnectionAsync(browser, connectionId));
        _clock.Advance(TimeSpan.FromHours(1));
        _tokenEndpoint.RefreshTokenLifetime = null;
        var refreshedWithout = await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
        var afterRefreshWithout = GrantExpiresAt(await OAuthFlow.ConnectionAsync(browser, connectionId));

        // Assert
        Assert.IsType<AccessTokenResult.Issued>(refreshedWith);
        Assert.IsType<AccessTokenResult.Issued>(refreshedWithout);
        Assert.Equal(3, _tokenEndpoint.RequestCount);
        var consentedAt = _clock.GetUtcNow().AddHours(-2);
        Assert.Equal(consentedAt.AddDays(7).UtcDateTime, afterConsent, TimeSpan.FromSeconds(1));
        Assert.Equal(consentedAt.AddHours(1).AddDays(6).UtcDateTime, afterRefreshWith, TimeSpan.FromSeconds(1));
        Assert.Equal(afterRefreshWith, afterRefreshWithout);
    }

    [Fact]
    public async Task Callback_ConsentDeclined_ShowsTheCodeTheExplanationAndTheGuideSection()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateAsync(browser, _tokenEndpoint);
        var started = await OAuthFlow.StartAsync(browser, connectionId, new { redirectChoice = "localhost" });

        // Act
        (await OAuthFlow.CallbackAsync(browser, $"error=access_denied&state={started.State}", "/cretflow/oauth/callback")).Dispose();

        // Assert
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        Assert.Equal("providerError", outcome.GetProperty("reason").GetString());
        Assert.Equal("access_denied", outcome.GetProperty("providerCode").GetString());
        Assert.False(string.IsNullOrWhiteSpace(outcome.GetProperty("explanation").GetString()));
        Assert.Equal(GoogleGuideSections.CalendarAccess, outcome.GetProperty("guideSection").GetString());
        Assert.Equal(0, _tokenEndpoint.RequestCount);
    }

    [Fact]
    public async Task ResponsesAndLogs_GoogleAuthorizationsRefreshesAndCalendarCalls_ContainNoCodeTokenSecretOrIdTokenContent()
    {
        // Arrange
        var capture = new ResponseCapture();
        var calendar = new FakeGoogleCalendar { AcceptsToken = token => _tokenEndpoint.IssuedAndReceivedValues.Contains(token) };
        calendar.Add("alex@example.com", "Alex Example", "owner", primary: true);
        using var application = Application()
            .WithGoogleCalendar(calendar)
            .WithSetting("Logging:LogLevel:Default", "Trace")
            .WithSetting("Logging:LogLevel:Microsoft.AspNetCore", "Trace")
            .WithSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore", "Trace")
            .WithSetting("Logging:LogLevel:System.Net.Http", "Trace");
        using var browser = await Browser.WithOwnerAsync(application, capture);
        var source = application.Services.GetRequiredService<IAccessTokenSource>();
        _tokenEndpoint.IssuesIdTokenOnRefresh = true;
        _tokenEndpoint.RefreshTokenLifetime = TimeSpan.FromDays(7);
        var createdId = await CreateAsync(browser, _tokenEndpoint);
        var ownedId = await CreateAsync(browser, _tokenEndpoint, label: "Fabrikam", clientId: "client-2.apps.googleusercontent.com", calendarAccess: "owned");
        var rejectedId = await CreateAsync(browser, _tokenEndpoint, label: "Northwind Traders", clientId: "client-3.apps.googleusercontent.com");

        // Act
        var (completed, redirect) = await AuthorizeAsync(browser, createdId);
        redirect.Dispose();
        await OAuthFlow.OutcomeAsync(browser, createdId, completed.AuthorizationId);
        (await AuthorizeAsync(browser, ownedId)).Redirect.Dispose();
        await browser.StatusAsync(HttpMethod.Post, $"/api/connections/{createdId}/calendars", new { name = "Contoso" });
        await browser.StatusAsync(HttpMethod.Get, $"/api/connections/{ownedId}/calendars");
        await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{ownedId}/target-calendar", new { calendarId = "alex@example.com" });
        _clock.Advance(TimeSpan.FromHours(1));
        var refreshed = await source.GetAccessTokenAsync(createdId, TestContext.Current.CancellationToken);
        calendar.AnswerNext(HttpStatusCode.Unauthorized, """{"error":{"code":401,"errors":[{"reason":"authError"}]}}""");
        await browser.StatusAsync(HttpMethod.Get, $"/api/connections/{ownedId}/calendars");
        await browser.StatusAsync(HttpMethod.Get, $"/api/connections/{ownedId}/calendars");
        _tokenEndpoint.IdTokens = (_, accountKey) => SyntheticIdToken.Google(accountKey, "client-9.apps.googleusercontent.com", AccountName);
        var (rejected, rejectedRedirect) = await AuthorizeAsync(browser, rejectedId);
        rejectedRedirect.Dispose();
        await OAuthFlow.OutcomeAsync(browser, rejectedId, rejected.AuthorizationId);
        _clock.Advance(TimeSpan.FromHours(1));
        var refusedRefresh = await source.GetAccessTokenAsync(createdId, TestContext.Current.CancellationToken);
        await browser.StatusAsync(HttpMethod.Get, "/api/connections");

        // Assert
        Assert.IsType<AccessTokenResult.Issued>(refreshed);
        Assert.IsType<AccessTokenResult.ReauthorizationRequired>(refusedRefresh);
        Assert.Contains(calendar.Requests, request => request.Method == HttpMethod.Post);
        Assert.True(calendar.Requests.Count(request => request.Method == HttpMethod.Get) >= 3, "The calendar fake was not asked to list.");
        var allIdTokens = _tokenEndpoint.IssuedAndReceivedValues.Where(value => value.EndsWith(SyntheticIdToken.Signature, StringComparison.Ordinal)).ToList();
        Assert.True(allIdTokens.Count >= 4, $"Only {allIdTokens.Count} id_tokens were issued.");
        string[] forbidden = [.. _tokenEndpoint.IssuedAndReceivedValues, .. allIdTokens.Select(SyntheticIdToken.PayloadPart), ((AccessTokenResult.Issued)refreshed).AccessToken];
        var responses = capture.Responses.Select(response => response[(response.IndexOf('\n', StringComparison.Ordinal) + 1)..]).ToList();
        foreach (var value in forbidden)
        {
            Assert.False(responses.Any(response => response.Contains(value, StringComparison.Ordinal)), $"A response holds forbidden value {Array.IndexOf(forbidden, value)}.");
            var logged = application.Logs.Entries.FirstOrDefault(entry => entry.Message.Contains(value, StringComparison.Ordinal) || entry.Exception?.ToString().Contains(value, StringComparison.Ordinal) == true);
            Assert.True(logged is null, $"A log entry of {logged?.Category} holds forbidden value {Array.IndexOf(forbidden, value)}.");
        }
    }

    internal static FakeTokenEndpoint Google()
    {
        // Google documents no rotation: a refresh answer carries no new refresh token.
        return new FakeTokenEndpoint
        {
            AccountKey = Subject,
            AccountName = AccountName,
            RotatesRefreshTokens = false,
            IdTokens = (clientId, accountKey) => SyntheticIdToken.Google(accountKey, clientId, AccountName),
        };
    }

    internal static object Connection(
        string label = "Contoso",
        string clientId = ClientId,
        string calendarAccess = "created",
        string redirectChoice = "localhost",
        string? secret = OAuthFlow.ClientSecret) => new
        {
            label,
            provider = "google",
            providerSettings = new { clientId, calendarAccess, redirectChoice },
            secret,
        };

    internal static async Task<Guid> CreateAsync(
        Browser browser,
        FakeTokenEndpoint tokenEndpoint,
        string label = "Contoso",
        string clientId = ClientId,
        string calendarAccess = "created",
        string redirectChoice = "localhost")
    {
        tokenEndpoint.ExpectSecret(clientId, OAuthFlow.ClientSecret);
        return await ConnectionEndpointsTests.CreateAsync(browser, Connection(label, clientId, calendarAccess, redirectChoice));
    }

    // The localhost redirect, as Google sends the browser there and the owner pastes it, or CretFlow at localhost.
    internal static async Task<(BrowserAuthorization Authorization, HttpResponseMessage Redirect)> AuthorizeAsync(Browser browser, FakeTokenEndpoint tokenEndpoint, Guid connectionId)
    {
        var authorization = await OAuthFlow.StartAsync(browser, connectionId, new { redirectChoice = "localhost" });
        var code = tokenEndpoint.SignIn(authorization.AuthorizationUrl);
        var redirect = await OAuthFlow.CallbackAsync(browser, OAuthFlow.Query(code, authorization.State), "/cretflow/oauth/callback");
        return (authorization, redirect);
    }

    private Task<(BrowserAuthorization Authorization, HttpResponseMessage Redirect)> AuthorizeAsync(Browser browser, Guid connectionId) =>
        AuthorizeAsync(browser, _tokenEndpoint, connectionId);

    private CretFlowApplication Application() =>
        new CretFlowApplication(_directory).WithTokenEndpoint(_tokenEndpoint).WithTimeProvider(_clock);

    // Whether the bytes of a data file hold the text, as SQLite stores it in either encoding.
    private static bool Holds(byte[] content, string text) =>
        content.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0 || content.AsSpan().IndexOf(Encoding.Unicode.GetBytes(text)) >= 0;

    private static DateTime GrantExpiresAt(JsonElement connection) => connection.GetProperty("grantExpiresAt").GetDateTime();

    private static async Task<JsonElement> SetupFactsAsync(Browser browser)
    {
        using var response = await browser.SendAsync(HttpMethod.Get, "/api/connections/setup/google");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
    }

    private static async Task<JsonElement> ErrorsAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("errors");

    private static string Single(JsonElement errors, string field) => Assert.Single(errors.GetProperty(field).EnumerateArray()).GetString()!;
}

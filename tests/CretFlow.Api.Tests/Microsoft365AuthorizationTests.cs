using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Microsoft365;
using CretFlow.Connectors.Tests;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// Microsoft 365 connections through the edge with the connector's own profile, against a fake of Microsoft's token
// endpoint that issues id_tokens for a configurable tenant, object id, audience and name (REQ-004, REQ-007, REQ-008,
// REQ-011, REQ-013, and the rules of the S-010 security review).
public sealed class Microsoft365AuthorizationTests : IDisposable
{
    private const string TenantId = "00000000-0000-0000-0000-000000000001";
    private const string OtherTenantId = "00000000-0000-0000-0000-000000000002";
    private const string WebClientId = "00000000-0000-0000-0000-00000000000a";
    private const string PublicClientId = "00000000-0000-0000-0000-00000000000b";
    private const string ObjectId = "00000000-0000-0000-0000-000000000011";
    private const string OtherObjectId = "00000000-0000-0000-0000-000000000012";
    private const string AccountName = "alex@contoso.example";
    private const string DefaultScope = "offline_access openid profile https://graph.microsoft.com/Calendars.ReadBasic";
    private const string AuthorityPrefix = $"https://login.microsoftonline.com/{TenantId}/oauth2/v2.0/";

    private readonly TestDirectory _directory = new();
    private readonly FakeTokenEndpoint _tokenEndpoint = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    // The claims of the id_tokens the fake issues; null audience is the client id of the request, null object id the
    // account the code or refresh token was issued for.
    private string _idTokenTenant = TenantId;
    private string? _idTokenAudience;
    private string? _idTokenObjectId;

    public Microsoft365AuthorizationTests()
    {
        _tokenEndpoint.AccountKey = ObjectId;
        _tokenEndpoint.GrantedScopes = ["openid", "profile", "https://graph.microsoft.com/Calendars.ReadBasic", "https://graph.microsoft.com/User.Read"];
        _tokenEndpoint.IdTokens = (clientId, accountKey) =>
            SyntheticIdToken.Microsoft(_idTokenTenant, _idTokenObjectId ?? accountKey, _idTokenAudience ?? clientId, AccountName);
    }

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Authorize_WebConnectionWithSecret_IsConnectedWithTheAccountNameAndSentTheSecretToTheTenantsEndpoint()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        _tokenEndpoint.ExpectSecret(WebClientId, OAuthFlow.ClientSecret);
        var connectionId = await ConnectionEndpointsTests.CreateAsync(browser, Web());

        // Act
        var started = await OAuthFlow.StartAsync(browser, connectionId);
        var code = _tokenEndpoint.SignIn(started.AuthorizationUrl);
        using var redirect = await OAuthFlow.CallbackAsync(browser, OAuthFlow.Query(code, started.State));

        // Assert
        Assert.Equal($"{AuthorityPrefix}authorize", started.AuthorizationUrl.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(started.AuthorizationUrl.Query);
        Assert.Equal(
            ["client_id", "code_challenge", "code_challenge_method", "prompt", "redirect_uri", "response_mode", "response_type", "scope", "state"],
            query.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(WebClientId, query["client_id"]);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("https://cretflow.contoso.example/oauth/callback", query["redirect_uri"]);
        Assert.Equal("query", query["response_mode"]);
        Assert.Equal(DefaultScope, query["scope"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal("select_account", query["prompt"]);
        Assert.Equal(OAuthFlow.ConnectionPage(connectionId, started.AuthorizationId), redirect.Headers.Location?.AbsoluteUri);
        var redemption = Assert.Single(_tokenEndpoint.Requests);
        Assert.Equal($"{AuthorityPrefix}token", redemption.Address.AbsoluteUri);
        Assert.Equal(OAuthFlow.ClientSecret, redemption.Form["client_secret"]);
        Assert.Equal(DefaultScope, redemption.Form["scope"]);
        Assert.Equal("https://cretflow.contoso.example/oauth/callback", redemption.Form["redirect_uri"]);
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal("connected", connection.GetProperty("state").GetString());
        Assert.Equal(AccountName, connection.GetProperty("accountName").GetString());
        Assert.Equal(
            ["https://graph.microsoft.com/Calendars.ReadBasic", "offline_access", "openid", "profile"],
            connection.GetProperty("grantedScopes").EnumerateArray().Select(scope => scope.GetString()));
    }

    [Fact]
    public async Task Create_MobileAndDesktopWithSecret_IsRefusedOnTheSecret()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, "/api/connections", MobileAndDesktop(secret: "synthetic-client-secret-2"));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Mobile and desktop", Single(await ErrorsAsync(response), "secret"), StringComparison.Ordinal);
        Assert.Empty(await ListAsync(browser));
    }

    [Fact]
    public async Task Authorize_MobileAndDesktop_SendsNoSecretAndTheLocalhostRedirect()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        _tokenEndpoint.ExpectSecret(PublicClientId, clientSecret: null);
        var connectionId = await ConnectionEndpointsTests.CreateAsync(browser, MobileAndDesktop());

        // Act
        var started = await OAuthFlow.StartAsync(browser, connectionId, new { redirectChoice = "localhost" });
        var code = _tokenEndpoint.SignIn(started.AuthorizationUrl);
        using var redirect = await OAuthFlow.CallbackAsync(browser, OAuthFlow.Query(code, started.State), "/cretflow/oauth/callback");

        // Assert
        Assert.Equal("http://localhost/cretflow/oauth/callback", started.Response.GetProperty("redirectUri").GetString());
        Assert.Equal("pasteBack", started.Response.GetProperty("completion").GetString());
        var redemption = Assert.Single(_tokenEndpoint.Requests);
        Assert.False(redemption.Form.ContainsKey("client_secret"));
        Assert.Equal("http://localhost/cretflow/oauth/callback", redemption.Form["redirect_uri"]);
        Assert.Equal(DefaultScope, redemption.Form["scope"]);
        Assert.Equal("connected", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task Create_WebWithoutSecret_IsRefusedExplainingThatTheWebPlatformRequiresOne()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, "/api/connections", Web(secret: null));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = await ErrorsAsync(response);
        Assert.Contains(errors.GetProperty("secret").EnumerateArray(), message => message.GetString()!.Contains("Web platform requires a client secret", StringComparison.Ordinal));
        Assert.Empty(await ListAsync(browser));
    }

    [Fact]
    public async Task Create_WebWithoutSecret_AnswersOneMessageOnTheSecretTheProfiles()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, "/api/connections", Web(secret: null));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.StartsWith("The Web platform requires a client secret", Single(await ErrorsAsync(response), "secret"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://cretflow.example.com", false)]
    [InlineData("http://localhost:5180", true)]
    public async Task Create_WebWithAnHttpPublicUrl_IsAllowedOnlyForLocalhost(string publicUrl, bool allowed)
    {
        // Arrange
        using var application = Application().WithSetting("CRETFLOW_PUBLIC_URL", publicUrl);
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, "/api/connections", Web());

        // Assert
        if (allowed)
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return;
        }

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("http redirect URI only for localhost", Single(await ErrorsAsync(response), "providerSettings.shape"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("common", WebClientId, "providerSettings.tenantId")]
    [InlineData("organizations", WebClientId, "providerSettings.tenantId")]
    [InlineData("consumers", WebClientId, "providerSettings.tenantId")]
    [InlineData("contoso.example", WebClientId, "providerSettings.tenantId")]
    [InlineData(TenantId, "client-1", "providerSettings.clientId")]
    public async Task Create_TenantOrClientIdThatIsNotAGuid_IsRefusedBeforeAnyAuthorization(string tenantId, string clientId, string field)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, "/api/connections", Web(clientId: clientId, tenantId: tenantId));

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("GUID", Single(await ErrorsAsync(response), field), StringComparison.Ordinal);
        Assert.Empty(await ListAsync(browser));
        Assert.Equal(0, _tokenEndpoint.RequestCount);
    }

    [Fact]
    public async Task Completion_IdTokenOfAnotherTenant_FailsAndTheOutcomeNamesThatTenant()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateWebAsync(browser);
        _idTokenTenant = OtherTenantId;

        // Act
        var (started, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
        redirect.Dispose();

        // Assert
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        Assert.Equal("failed", outcome.GetProperty("status").GetString());
        Assert.Equal("accountRejected", outcome.GetProperty("reason").GetString());
        Assert.Contains(OtherTenantId, outcome.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Contains(OtherTenantId, outcome.GetProperty("explanation").GetString(), StringComparison.Ordinal);
        Assert.Equal(new Microsoft365AuthorizationProfile().AccountRejectedAction, outcome.GetProperty("action").GetString());
        Assert.Equal("Sign in with an account of the tenant you entered.", outcome.GetProperty("action").GetString());
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal("pending", connection.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, connection.GetProperty("accountName").ValueKind);
    }

    [Fact]
    public async Task Completion_IdTokenForAnotherApplication_IsRefusedAsARejectedAccount()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateWebAsync(browser);
        _idTokenAudience = PublicClientId;

        // Act
        var (started, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
        redirect.Dispose();

        // Assert
        Assert.Equal("accountRejected", (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetProperty("reason").GetString());
        Assert.Equal("pending", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task Completion_MalformedIdToken_FailsWithoutLoggingOrAnsweringItsContent()
    {
        // Arrange
        using var application = Application().WithSetting("Logging:LogLevel:Default", "Trace");
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateWebAsync(browser);
        var malformed = SyntheticIdToken.WithPayload("{\"synthetic-claim\":\"synthetic-unreadable-value\"");
        _tokenEndpoint.IdTokens = (_, _) => malformed;

        // Act
        var (started, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
        redirect.Dispose();
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);

        // Assert
        Assert.Equal("accountRejected", outcome.GetProperty("reason").GetString());
        foreach (var value in new[] { malformed, SyntheticIdToken.PayloadPart(malformed), "synthetic-unreadable-value" })
        {
            Assert.DoesNotContain(value, outcome.GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain(application.Logs.Entries, entry => entry.Message.Contains(value, StringComparison.Ordinal) || entry.Exception?.ToString().Contains(value, StringComparison.Ordinal) == true);
        }
    }

    [Fact]
    public async Task Completion_ResponseWithoutScope_ReadsAsTheScopesRequested()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateWebAsync(browser);
        _tokenEndpoint.OmitsScope = true;

        // Act
        (await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId)).Redirect.Dispose();

        // Assert
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal("connected", connection.GetProperty("state").GetString());
        Assert.Equal(DefaultScope.Split(' ').Order(StringComparer.Ordinal), connection.GetProperty("grantedScopes").EnumerateArray().Select(scope => scope.GetString()));
    }

    [Fact]
    public async Task Completion_ResponseWithoutTheCalendarScope_FailsNamingThePermission()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateWebAsync(browser);
        _tokenEndpoint.GrantedScopes = ["openid", "profile", "https://graph.microsoft.com/User.Read"];

        // Act
        var (started, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
        redirect.Dispose();

        // Assert
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        Assert.Equal("scopeMissing", outcome.GetProperty("reason").GetString());
        Assert.Equal("Calendars.ReadBasic", outcome.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Start_ConnectionThatRequiresCalendarsRead_AsksForCalendarsReadInPlaceOfCalendarsReadBasic()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var defaultId = await CreateWebAsync(browser);
        var fullId = await AddConnectionRequiringAsync(application, "Fabrikam", ["offline_access", "openid", Microsoft365Scopes.CalendarsRead]);

        // Act
        var defaultStart = await OAuthFlow.StartAsync(browser, defaultId);
        var fullStart = await OAuthFlow.StartAsync(browser, fullId, new { redirectChoice = "localhost" });

        // Assert
        Assert.Equal(DefaultScope, QueryHelpers.ParseQuery(defaultStart.AuthorizationUrl.Query)["scope"]);
        Assert.Equal("offline_access openid profile https://graph.microsoft.com/Calendars.Read", QueryHelpers.ParseQuery(fullStart.AuthorizationUrl.Query)["scope"]);
    }

    [Fact]
    public async Task Reauthorization_SignedInWithAnotherObjectId_IsRefusedAndKeepsTheStoredRefreshToken()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateWebAsync(browser);
        (await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId)).Redirect.Dispose();
        var before = ConnectionSeed.StoredValues(_directory, "Contoso");
        _tokenEndpoint.AccountKey = OtherObjectId;

        // Act
        var (started, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
        redirect.Dispose();

        // Assert
        var query = QueryHelpers.ParseQuery(started.AuthorizationUrl.Query);
        Assert.Equal(AccountName, query["login_hint"]);
        Assert.False(query.ContainsKey("prompt"));
        Assert.Equal("accountMismatch", (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetProperty("reason").GetString());
        Assert.Equal(before, ConnectionSeed.StoredValues(_directory, "Contoso"));
        Assert.Equal("connected", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task Completion_SecondConnectionForTheSameClientAndAccount_IsRefusedPointingToTheFirst()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var firstId = await CreateWebAsync(browser);
        (await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, firstId)).Redirect.Dispose();
        var secondId = await ConnectionEndpointsTests.CreateAsync(browser, Web("Fabrikam"));

        // Act
        var (started, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, secondId);
        redirect.Dispose();

        // Assert
        var outcome = await OAuthFlow.OutcomeAsync(browser, secondId, started.AuthorizationId);
        Assert.Equal("duplicateAccount", outcome.GetProperty("reason").GetString());
        Assert.Equal(firstId.ToString(), outcome.GetProperty("detail").GetString());
        Assert.Equal("pending", (await OAuthFlow.ConnectionAsync(browser, secondId)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task Callback_AdminConsentRequired_ShowsTheCodeTheExplanationAndTheGuideSectionForTheTenantsAdministrator()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateWebAsync(browser);
        var started = await OAuthFlow.StartAsync(browser, connectionId);
        var description = Uri.EscapeDataString("AADSTS90094: The grant requires admin permission.");

        // Act
        (await OAuthFlow.CallbackAsync(browser, $"error=invalid_request&error_description={description}&state={started.State}")).Dispose();

        // Assert
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        Assert.Equal("providerError", outcome.GetProperty("reason").GetString());
        Assert.Equal("AADSTS90094", outcome.GetProperty("providerCode").GetString());
        Assert.Equal("invalid_request", outcome.GetProperty("providerError").GetString());
        Assert.Contains("administrator", outcome.GetProperty("explanation").GetString(), StringComparison.Ordinal);
        Assert.Equal(Microsoft365GuideSections.WhatToAskTheTenantsAdministrator, outcome.GetProperty("guideSection").GetString());
        Assert.Equal(0, _tokenEndpoint.RequestCount);
    }

    // S-058: the section of the guide is worked out from the stored codes each time an outcome or an attention item is
    // read. Its anchor is stored nowhere, so a refusal recorded before a section was renamed leads to the section under
    // its name of today.
    [Fact]
    public async Task RefusedRefreshAndRefusedSignIn_ThatNeedAnAdministratorOfTheTenant_AnswerTheSectionAndStoreNothingOfItsAnchor()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateWebAsync(browser);
        (await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId)).Redirect.Dispose();
        _clock.Advance(TimeSpan.FromHours(1));
        _tokenEndpoint.AnswerNextWithBody(HttpStatusCode.BadRequest, "application/json", """{"error":"invalid_grant","error_description":"synthetic description without a number","error_codes":[53003]}""");
        var description = Uri.EscapeDataString("AADSTS90094: The grant requires admin permission.");

        // Act: a refresh that Conditional Access blocks raises the attention item; the sign-in after it needs consent.
        await application.Services.GetRequiredService<IAccessTokenSource>().GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
        var started = await OAuthFlow.StartAsync(browser, connectionId);
        (await OAuthFlow.CallbackAsync(browser, $"error=invalid_request&error_description={description}&state={started.State}")).Dispose();
        var item = Assert.Single(await AttentionTests.ItemsAsync(browser));
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        var files = DataFiles.Read(_directory, "cretflow.db*", SearchOption.TopDirectoryOnly);

        // Assert
        Assert.Equal("AADSTS53003", item.GetProperty("details").GetProperty("providerCode").GetString());
        Assert.Equal("what-to-ask-the-tenants-administrator", item.GetProperty("explanation").GetProperty("guideSection").GetString());
        Assert.Equal("AADSTS90094", outcome.GetProperty("providerCode").GetString());
        Assert.Equal("what-to-ask-the-tenants-administrator", outcome.GetProperty("guideSection").GetString());
        Assert.Contains(files, file => Holds(file.Content, "AADSTS90094"));
        Assert.Contains(files, file => Holds(file.Content, "AADSTS53003"));
        Assert.All(files, file => Assert.False(Holds(file.Content, "what-to-ask"), $"{file.Name} holds the anchor of a guide section."));
    }

    [Fact]
    public async Task Callback_UnknownAadstsCode_IsShownVerbatimWithoutAnExplanation()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateWebAsync(browser);
        var started = await OAuthFlow.StartAsync(browser, connectionId);
        var description = Uri.EscapeDataString("AADSTS99999: A synthetic error nobody explains.");

        // Act
        (await OAuthFlow.CallbackAsync(browser, $"error=invalid_request&error_description={description}&state={started.State}")).Dispose();

        // Assert
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        Assert.Equal("AADSTS99999", outcome.GetProperty("providerCode").GetString());
        Assert.Equal("AADSTS99999: A synthetic error nobody explains.", outcome.GetProperty("description").GetString());
        Assert.Equal(JsonValueKind.Null, outcome.GetProperty("explanation").ValueKind);
        Assert.Equal(JsonValueKind.Null, outcome.GetProperty("action").ValueKind);
        Assert.Equal(Microsoft365GuideSections.Troubleshooting, outcome.GetProperty("guideSection").GetString());
    }

    [Fact]
    public async Task Refresh_IdTokenOfTheSameOrAnotherAccount_IsAcceptedOrRequiresReauthorization()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var source = application.Services.GetRequiredService<IAccessTokenSource>();
        var connectionId = await CreateWebAsync(browser);
        (await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId)).Redirect.Dispose();
        _tokenEndpoint.IssuesIdTokenOnRefresh = true;

        // Act
        _clock.Advance(TimeSpan.FromHours(1));
        var sameAccount = await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
        _clock.Advance(TimeSpan.FromHours(1));
        _idTokenObjectId = OtherObjectId;
        var otherAccount = await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<AccessTokenResult.Issued>(sameAccount);
        Assert.Equal(ReauthorizationReason.GrantRejected, Assert.IsType<AccessTokenResult.ReauthorizationRequired>(otherAccount).Reason);
        Assert.Equal(3, _tokenEndpoint.RequestCount);
        Assert.All(_tokenEndpoint.Requests.Skip(1), request => Assert.Equal(DefaultScope, request.Form["scope"]));
    }

    [Fact]
    public async Task Refresh_ResponseWithoutScopeOrWithoutTheCalendarScope_KeepsTheGrantOrIsAMissingScope()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var source = application.Services.GetRequiredService<IAccessTokenSource>();
        var connectionId = await CreateWebAsync(browser);
        (await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId)).Redirect.Dispose();
        var grantedBefore = (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("grantedScopes").GetRawText();

        // Act
        _tokenEndpoint.OmitsScope = true;
        _clock.Advance(TimeSpan.FromHours(1));
        var withoutScope = await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
        var grantedAfter = (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("grantedScopes").GetRawText();
        _tokenEndpoint.OmitsScope = false;
        _tokenEndpoint.GrantedScopes = ["https://graph.microsoft.com/User.Read"];
        _clock.Advance(TimeSpan.FromHours(1));
        var withoutCalendar = await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<AccessTokenResult.Issued>(withoutScope);
        Assert.Equal(grantedBefore, grantedAfter);
        Assert.Equal(ReauthorizationReason.ScopeMissing, Assert.IsType<AccessTokenResult.ReauthorizationRequired>(withoutCalendar).Reason);
    }

    [Theory]
    [InlineData("temporarily_unavailable", false)]
    [InlineData("server_error", false)]
    [InlineData("invalid_grant", true)]
    public async Task Refresh_ErrorWithAnAadstsNumber_IsClassifiedByTheOAuthErrorOnly(string error, bool permanent)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var source = application.Services.GetRequiredService<IAccessTokenSource>();
        var connectionId = await CreateWebAsync(browser);
        (await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId)).Redirect.Dispose();
        _clock.Advance(TimeSpan.FromHours(1));
        for (var i = 0; i < 4; i++)
        {
            _tokenEndpoint.AnswerNextWithBody(HttpStatusCode.BadRequest, "application/json", $$"""{"error":"{{error}}","error_description":"AADSTS700082: synthetic.","error_codes":[700082]}""");
        }

        // Act
        var result = await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        // Since S-015 a failure for good moves the connection; the AADSTS number decides neither way.
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        if (permanent)
        {
            Assert.Equal(ReauthorizationReason.GrantRejected, Assert.IsType<AccessTokenResult.ReauthorizationRequired>(result).Reason);
            Assert.Equal("reauthorizationRequired", connection.GetProperty("state").GetString());
            Assert.Equal("AADSTS700082", connection.GetProperty("providerCode").GetString());
        }
        else
        {
            Assert.IsType<AccessTokenResult.TemporarilyUnavailable>(result);
            Assert.Equal("connected", connection.GetProperty("state").GetString());
        }
    }

    // S-015: the same invalid_grant without an AADSTS number is an expired grant at a refresh and an expired sign-in code
    // at a redemption.
    [Fact]
    public async Task InvalidGrantWithoutANumber_AtARefreshAndAtARedemption_IsExplainedForItsStage()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateWebAsync(browser);
        (await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId)).Redirect.Dispose();
        _clock.Advance(TimeSpan.FromHours(1));
        _tokenEndpoint.AnswerNextWithBody(HttpStatusCode.BadRequest, "application/json", """{"error":"invalid_grant","error_description":"synthetic description without a number"}""");

        // Act
        var refresh = await application.Services.GetRequiredService<IAccessTokenSource>().GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
        var item = Assert.Single(await AttentionTests.ItemsAsync(browser));
        var started = await OAuthFlow.StartAsync(browser, connectionId);
        var code = _tokenEndpoint.SignIn(started.AuthorizationUrl);
        _tokenEndpoint.ExpireCode(code);
        (await OAuthFlow.CallbackAsync(browser, OAuthFlow.Query(code, started.State))).Dispose();
        var redemption = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);

        // Assert
        Assert.Equal(ReauthorizationReason.GrantRejected, Assert.IsType<AccessTokenResult.ReauthorizationRequired>(refresh).Reason);
        Assert.Equal("invalid_grant", item.GetProperty("details").GetProperty("providerCode").GetString());
        Assert.Equal("refresh", item.GetProperty("details").GetProperty("stage").GetString());
        var explanation = item.GetProperty("explanation");
        Assert.Contains("authorization expired or was revoked", explanation.GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Equal(Microsoft365GuideSections.Reauthorization, explanation.GetProperty("guideSection").GetString());
        Assert.Equal("reauthorize", item.GetProperty("action").GetProperty("kind").GetString());
        Assert.Equal("failed", redemption.GetProperty("status").GetString());
        Assert.Equal("invalid_grant", redemption.GetProperty("providerCode").GetString());
        Assert.Contains("sign-in code expired", redemption.GetProperty("explanation").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidGrantWithoutANumber_AtTheRedirect_IsShownVerbatimWithoutTheExplanationOfAnotherStage()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateWebAsync(browser);
        var started = await OAuthFlow.StartAsync(browser, connectionId);

        // Act
        (await OAuthFlow.CallbackAsync(browser, $"error=invalid_grant&state={Uri.EscapeDataString(started.State)}")).Dispose();
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);

        // Assert
        Assert.Equal("failed", outcome.GetProperty("status").GetString());
        Assert.Equal("invalid_grant", outcome.GetProperty("providerCode").GetString());
        Assert.Equal(JsonValueKind.Null, outcome.GetProperty("explanation").ValueKind);
        Assert.Equal(Microsoft365GuideSections.Troubleshooting, outcome.GetProperty("guideSection").GetString());
        Assert.Equal("Redirect", SqliteFile.Scalar(_directory.DatabasePath, "SELECT ProviderErrorStage FROM PendingAuthorizations"));
        Assert.Equal(0, _tokenEndpoint.RequestCount);
    }

    [Fact]
    public async Task SetupFacts_HttpsPublicUrl_ListRedirectAndPlatformPerShapeAndThePermissionsWithTheirMeaning()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        var facts = await SetupFactsAsync(browser);

        // Assert
        var shapes = facts.GetProperty("shapes").EnumerateArray().ToDictionary(shape => shape.GetProperty("name").GetString()!);
        Assert.Equal(["public", "web"], shapes.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("Web", shapes["web"].GetProperty("platform").GetString());
        Assert.Equal("https://cretflow.contoso.example/oauth/callback", shapes["web"].GetProperty("redirectUri").GetString());
        Assert.Equal("automatic", shapes["web"].GetProperty("completion").GetString());
        Assert.True(shapes["web"].GetProperty("allowed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, shapes["web"].GetProperty("notAllowedReason").ValueKind);
        Assert.Equal("Mobile and desktop applications", shapes["public"].GetProperty("platform").GetString());
        Assert.Equal("http://localhost/cretflow/oauth/callback", shapes["public"].GetProperty("redirectUri").GetString());
        Assert.Equal("pasteBack", shapes["public"].GetProperty("completion").GetString());
        Assert.True(shapes["public"].GetProperty("allowed").GetBoolean());
        var permissions = facts.GetProperty("permissions").EnumerateArray().ToList();
        Assert.Equal(["Calendars.ReadBasic", "offline_access", "openid", "profile"], permissions.Select(permission => permission.GetProperty("name").GetString()));
        Assert.All(permissions, permission => Assert.InRange(permission.GetProperty("meaning").GetString()!.Length, 1, 60));
    }

    [Fact]
    public async Task SetupFacts_HttpPublicUrlOnAnotherHost_SayWhyTheWebShapeIsNotAllowed()
    {
        // Arrange
        using var application = Application().WithSetting("CRETFLOW_PUBLIC_URL", "http://cretflow.example.com");
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        var facts = await SetupFactsAsync(browser);

        // Assert
        var web = facts.GetProperty("shapes").EnumerateArray().Single(shape => shape.GetProperty("name").GetString() == "web");
        Assert.False(web.GetProperty("allowed").GetBoolean());
        Assert.Contains("only for localhost", web.GetProperty("notAllowedReason").GetString(), StringComparison.Ordinal);
        Assert.Equal("http://cretflow.example.com/oauth/callback", web.GetProperty("redirectUri").GetString());
    }

    // S-053: the wizard preselects Mobile and desktop where these facts say that it returns by itself, and the first
    // allowed shape elsewhere. That is CretFlow at http://localhost, on any port and with the name in any case; another
    // loopback form is not localhost to CretFlow (Web is not allowed there), and HTTPS or a path makes the sign-in paste
    // back.
    [Theory]
    [InlineData("http://localhost:8080", "automatic", true)]
    [InlineData("http://LOCALHOST:8080", "automatic", true)]
    [InlineData("http://localhost", "automatic", true)]
    [InlineData("http://127.0.0.1:8080", "pasteBack", false)]
    [InlineData("http://[::1]:8080", "pasteBack", false)]
    [InlineData("https://localhost:8443", "pasteBack", true)]
    [InlineData("http://localhost:8080/cretflow", "pasteBack", true)]
    public async Task SetupFacts_PublicUrlOnLocalhostOrAnotherLoopbackForm_SayWhetherMobileAndDesktopReturnsByItself(string publicUrl, string completion, bool webAllowed)
    {
        // Arrange
        using var application = Application().WithSetting("CRETFLOW_PUBLIC_URL", publicUrl);
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        var facts = await SetupFactsAsync(browser);

        // Assert
        var shapes = facts.GetProperty("shapes").EnumerateArray().ToDictionary(shape => shape.GetProperty("name").GetString()!);
        Assert.True(shapes["public"].GetProperty("allowed").GetBoolean());
        Assert.Equal(completion, shapes["public"].GetProperty("completion").GetString());
        Assert.Equal(webAllowed, shapes["web"].GetProperty("allowed").GetBoolean());
    }

    [Fact]
    public async Task SetupFacts_WithoutSession_AnswersUnauthorized()
    {
        // Arrange
        using var application = Application();
        using (await Browser.WithOwnerAsync(application))
        {
        }

        using var visitor = new Browser(application);

        // Act
        var status = await visitor.StatusAsync(HttpMethod.Get, "/api/connections/setup/microsoft365");

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, status);
    }

    [Fact]
    public async Task ResponsesAndLogs_MicrosoftAuthorizationsAndRefreshes_ContainNoTokenAndNoIdTokenContent()
    {
        // Arrange
        var capture = new ResponseCapture();
        using var application = Application()
            .WithSetting("Logging:LogLevel:Default", "Trace")
            .WithSetting("Logging:LogLevel:Microsoft.AspNetCore", "Trace")
            .WithSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore", "Trace")
            .WithSetting("Logging:LogLevel:System.Net.Http", "Trace");
        using var browser = await Browser.WithOwnerAsync(application, capture);
        var source = application.Services.GetRequiredService<IAccessTokenSource>();
        var connectionId = await CreateWebAsync(browser);
        var fabrikamId = await ConnectionEndpointsTests.CreateAsync(browser, Web("Fabrikam", clientId: PublicClientId));
        _tokenEndpoint.ExpectSecret(PublicClientId, OAuthFlow.ClientSecret);
        _tokenEndpoint.IssuesIdTokenOnRefresh = true;

        // Act
        var (completed, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
        redirect.Dispose();
        await OAuthFlow.OutcomeAsync(browser, connectionId, completed.AuthorizationId);
        _clock.Advance(TimeSpan.FromHours(1));
        var refreshed = await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
        _idTokenTenant = OtherTenantId;
        var (rejected, rejectedRedirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, fabrikamId);
        rejectedRedirect.Dispose();
        await OAuthFlow.OutcomeAsync(browser, fabrikamId, rejected.AuthorizationId);
        _clock.Advance(TimeSpan.FromHours(1));
        var refusedRefresh = await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
        await browser.StatusAsync(HttpMethod.Get, "/api/connections");

        // Assert
        Assert.IsType<AccessTokenResult.Issued>(refreshed);
        Assert.IsType<AccessTokenResult.ReauthorizationRequired>(refusedRefresh);
        var idTokens = _tokenEndpoint.IssuedAndReceivedValues.Where(value => value.EndsWith(SyntheticIdToken.Signature, StringComparison.Ordinal)).ToList();
        Assert.True(idTokens.Count >= 3, $"Only {idTokens.Count} id_tokens were issued.");
        string[] forbidden = [.. _tokenEndpoint.IssuedAndReceivedValues, .. idTokens.Select(SyntheticIdToken.PayloadPart), ((AccessTokenResult.Issued)refreshed).AccessToken];
        var responses = capture.Responses.Select(response => response[(response.IndexOf('\n', StringComparison.Ordinal) + 1)..]).ToList();
        foreach (var value in forbidden)
        {
            Assert.False(responses.Any(response => response.Contains(value, StringComparison.Ordinal)), $"A response holds forbidden value {Array.IndexOf(forbidden, value)}.");
            var logged = application.Logs.Entries.FirstOrDefault(entry => entry.Message.Contains(value, StringComparison.Ordinal) || entry.Exception?.ToString().Contains(value, StringComparison.Ordinal) == true);
            Assert.True(logged is null, $"A log entry of {logged?.Category} holds forbidden value {Array.IndexOf(forbidden, value)}.");
        }
    }

    private CretFlowApplication Application() =>
        new CretFlowApplication(_directory).WithTokenEndpoint(_tokenEndpoint).WithTimeProvider(_clock);

    // Whether the bytes of a data file hold the text, as SQLite stores it in either encoding.
    private static bool Holds(byte[] content, string text) =>
        content.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0 || content.AsSpan().IndexOf(Encoding.Unicode.GetBytes(text)) >= 0;

    private async Task<Guid> CreateWebAsync(Browser browser)
    {
        _tokenEndpoint.ExpectSecret(WebClientId, OAuthFlow.ClientSecret);
        return await ConnectionEndpointsTests.CreateAsync(browser, Web());
    }

    private static object Web(string label = "Contoso", string clientId = WebClientId, string tenantId = TenantId, string? secret = OAuthFlow.ClientSecret) => new
    {
        label,
        provider = "microsoft365",
        providerSettings = new { clientId, tenantId, shape = "web", redirectChoice = "public" },
        secret,
    };

    private static object MobileAndDesktop(string? secret = null) => new
    {
        label = "Fabrikam",
        provider = "microsoft365",
        providerSettings = new { clientId = PublicClientId, tenantId = TenantId, shape = "public", redirectChoice = "localhost" },
        secret,
    };

    // A pending connection whose required scopes M-003 would set, stored through the entity.
    private static async Task<Guid> AddConnectionRequiringAsync(CretFlowApplication application, string label, IReadOnlyList<string> requiredScopes)
    {
        await using var scope = application.Services.CreateAsyncScope();
        var settings = new ProviderSettings { ClientId = PublicClientId, TenantId = TenantId, Shape = RegistrationShape.Public, RedirectChoice = RedirectChoice.Localhost };
        var connection = Connection.Create(Guid.NewGuid(), ProviderKeys.Microsoft365, label, new ConnectionAppDetails(settings, ClientSecret: null, SecretExpiresOn: null), requiredScopes);
        scope.ServiceProvider.GetRequiredService<IConnectionRepository>().Add(connection);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        return connection.Id;
    }

    private static async Task<JsonElement> SetupFactsAsync(Browser browser)
    {
        using var response = await browser.SendAsync(HttpMethod.Get, "/api/connections/setup/microsoft365");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
    }

    private static async Task<JsonElement> ErrorsAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("errors");

    private static string Single(JsonElement errors, string field) => Assert.Single(errors.GetProperty(field).EnumerateArray()).GetString()!;

    private static async Task<List<JsonElement>> ListAsync(Browser browser)
    {
        using var response = await browser.SendAsync(HttpMethod.Get, "/api/connections");
        return (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("connections").EnumerateArray().ToList();
    }
}

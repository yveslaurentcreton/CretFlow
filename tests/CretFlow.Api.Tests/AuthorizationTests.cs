using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using CretFlow.Api.Connections;
using CretFlow.Connectors.Authorization;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// Starting an authorization and completing it at the redirect endpoint (REQ-054, REQ-008, REQ-003 item 5), against
// the fake token endpoint and the test profile.
public sealed class AuthorizationTests : IDisposable
{
    private readonly TestDirectory _directory = new();
    private readonly FakeTokenEndpoint _tokenEndpoint = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Start_ConnectionOfTheTestProfile_SendsTheBrowserWithPkceAndALongStateAndRedeemsWithTheMatchingVerifier()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/connections/{connectionId}/authorization", new { redirectChoice = "public" });
        var started = await OAuthFlow.StartAsync(browser, connectionId);
        var code = _tokenEndpoint.SignIn(started.AuthorizationUrl);
        using var redirect = await OAuthFlow.CallbackAsync(browser, OAuthFlow.Query(code, started.State));

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var query = QueryHelpers.ParseQuery(started.AuthorizationUrl.Query);
        Assert.Equal("https://login.microsoftonline.com/synthetic/authorize", started.AuthorizationUrl.GetLeftPart(UriPartial.Path));
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("client-1", query["client_id"]);
        Assert.Equal($"{SyntheticAuthorizationProfile.RequiredScope} openid", query["scope"]);
        Assert.Equal("https://cretflow.contoso.example/oauth/callback", query["redirect_uri"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.True(started.State.Length >= 43 && Base64Url.DecodeFromChars(started.State).Length >= 16, "The state has fewer than 128 random bits.");
        Assert.Equal("https://cretflow.contoso.example/oauth/callback", started.Response.GetProperty("redirectUri").GetString());
        Assert.Equal("automatic", started.Response.GetProperty("completion").GetString());
        Assert.Equal(_clock.GetUtcNow().UtcDateTime.AddMinutes(10), started.Response.GetProperty("expiresAt").GetDateTime().ToUniversalTime());
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), header => header.StartsWith(AuthorizationRoutes.BrowserBindingCookieName + "=", StringComparison.Ordinal));
        Assert.Contains("max-age=600", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        var redemption = Assert.Single(_tokenEndpoint.Requests);
        Assert.Equal("authorization_code", redemption.GrantType);
        Assert.Equal(query["code_challenge"], Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(redemption.Form["code_verifier"]))));
        Assert.Equal("https://cretflow.contoso.example/oauth/callback", redemption.Form["redirect_uri"]);
        Assert.Equal(OAuthFlow.ClientSecret, redemption.Form["client_secret"]);
        Assert.Equal(OAuthFlow.ConnectionPage(connectionId, started.AuthorizationId), redirect.Headers.Location?.AbsoluteUri);
    }

    [Theory]
    [InlineData("/oauth/callback")]
    [InlineData("/cretflow/oauth/callback")]
    public async Task Callback_ValidStateOfThisBrowser_ConnectsTheConnectionAndSendsTheBrowserToIt(string path)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
        var started = await OAuthFlow.StartAsync(browser, connectionId);
        var code = _tokenEndpoint.SignIn(started.AuthorizationUrl);

        // Act
        using var redirect = await OAuthFlow.CallbackAsync(browser, OAuthFlow.Query(code, started.State), path);

        // Assert
        Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
        Assert.Equal(OAuthFlow.ConnectionPage(connectionId, started.AuthorizationId), redirect.Headers.Location?.AbsoluteUri);
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        Assert.Equal("completed", outcome.GetProperty("status").GetString());
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal("connected", connection.GetProperty("state").GetString());
        Assert.Equal(_tokenEndpoint.AccountName, connection.GetProperty("accountName").GetString());
        Assert.Equal(["openid", SyntheticAuthorizationProfile.RequiredScope], connection.GetProperty("grantedScopes").EnumerateArray().Select(scope => scope.GetString()));
        var stored = ConnectionSeed.StoredValues(_directory, "Contoso");
        Assert.Equal("synthetic-refresh-token-2", ConnectionSeed.Unprotect(application, CredentialKind.RefreshToken, stored.RefreshToken!));
    }

    public enum ForeignState
    {
        OtherBrowser,
        Expired,
        Used,
        Unknown,
    }

    [Theory]
    [InlineData(ForeignState.OtherBrowser)]
    [InlineData(ForeignState.Expired)]
    [InlineData(ForeignState.Used)]
    [InlineData(ForeignState.Unknown)]
    public async Task Callback_StateThatIsNotThisBrowsersOpenOne_RedeemsNothingAndLogsWithoutTheCode(ForeignState foreignState)
    {
        // Arrange
        using var application = Application();
        using var owner = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(owner, _tokenEndpoint);
        var started = await OAuthFlow.StartAsync(owner, connectionId);
        var code = _tokenEndpoint.SignIn(started.AuthorizationUrl);
        using var otherBrowser = new Browser(application);
        Assert.Equal(HttpStatusCode.NoContent, await otherBrowser.SignInAsync());
        await OAuthFlow.StartAsync(otherBrowser, connectionId);
        var browser = foreignState is ForeignState.OtherBrowser ? otherBrowser : owner;
        var state = foreignState is ForeignState.Unknown ? "synthetic-unknown-state-1" : started.State;
        if (foreignState is ForeignState.Expired)
        {
            _clock.Advance(TimeSpan.FromMinutes(10));
        }

        var requestsBefore = 0;
        if (foreignState is ForeignState.Used)
        {
            using var first = await OAuthFlow.CallbackAsync(owner, OAuthFlow.Query(code, state));
            requestsBefore = _tokenEndpoint.RequestCount;
        }

        // Act
        using var redirect = await OAuthFlow.CallbackAsync(browser, OAuthFlow.Query(code, state));

        // Assert
        Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
        Assert.Equal(OAuthFlow.InvalidPage, redirect.Headers.Location?.AbsoluteUri);
        Assert.Equal(requestsBefore, _tokenEndpoint.RequestCount);
        Assert.Contains(application.Logs.Entries, entry => entry.Message.StartsWith("An authorization answer was refused and nothing was redeemed", StringComparison.Ordinal));
        Assert.DoesNotContain(application.Logs.Entries, entry => entry.Message.Contains(code, StringComparison.Ordinal) || entry.Message.Contains(state, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Callback_ReplayWhileTheFirstRedemptionRuns_IsRefusedAsUsedBeforeTheTokenAnswers()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
        var started = await OAuthFlow.StartAsync(browser, connectionId);
        var code = _tokenEndpoint.SignIn(started.AuthorizationUrl);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tokenEndpoint.Gate = gate;

        // Act
        var first = OAuthFlow.CallbackAsync(browser, OAuthFlow.Query(code, started.State));
        await Eventually.WaitUntilAsync("the first redemption at the token endpoint", () => _tokenEndpoint.RequestCount == 1);
        using var replay = await OAuthFlow.CallbackAsync(browser, OAuthFlow.Query(code, started.State));
        gate.SetResult();
        using var completed = await first;

        // Assert
        Assert.Equal(OAuthFlow.InvalidPage, replay.Headers.Location?.AbsoluteUri);
        Assert.Equal(OAuthFlow.ConnectionPage(connectionId, started.AuthorizationId), completed.Headers.Location?.AbsoluteUri);
        Assert.Equal(1, _tokenEndpoint.RequestCount);
    }

    [Fact]
    public async Task Callback_BrowserLeavesWhileTheRedemptionRuns_CompletesTheConnectionAnyway()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
        var started = await OAuthFlow.StartAsync(browser, connectionId);
        var code = _tokenEndpoint.SignIn(started.AuthorizationUrl);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tokenEndpoint.Gate = gate;
        using var leaving = new CancellationTokenSource();

        // Act
        var callback = browser.Client.GetAsync(new Uri($"/oauth/callback?{OAuthFlow.Query(code, started.State)}", UriKind.Relative), leaving.Token);
        await Eventually.WaitUntilAsync("the redemption at the token endpoint", () => _tokenEndpoint.RequestCount == 1);
        await leaving.CancelAsync();
        gate.SetResult();
        var left = await Record.ExceptionAsync(() => callback);
        await Eventually.WaitUntilAsync("the stored refresh token", () => ConnectionSeed.StoredValues(_directory, "Contoso").RefreshToken is not null);

        // Assert
        Assert.IsAssignableFrom<OperationCanceledException>(left);
        Assert.Equal("completed", (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetProperty("status").GetString());
        Assert.Equal("connected", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task Callback_ProfileFailsWhileReadingTheTokenResponse_RecordsAFailureAndSendsTheBrowserToTheConnection()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory)
            .WithSyntheticProfiles(provider => new SyntheticAuthorizationProfile(provider) { FailsWhileReading = true })
            .WithTokenEndpoint(_tokenEndpoint)
            .WithTimeProvider(_clock);
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);

        // Act
        var (started, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
        using var _ = redirect;

        // Assert
        Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
        Assert.Equal(OAuthFlow.ConnectionPage(connectionId, started.AuthorizationId), redirect.Headers.Location?.AbsoluteUri);
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        Assert.Equal("failed", outcome.GetProperty("status").GetString());
        Assert.Equal("interrupted", outcome.GetProperty("reason").GetString());
        Assert.Equal("Try again.", outcome.GetProperty("action").GetString());
        Assert.Null(ConnectionSeed.StoredValues(_directory, "Contoso").RefreshToken);
    }

    [Fact]
    public async Task Outcome_UsedWithoutOutcomePastItsLifetime_ReadsAsInterrupted()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
        var started = await OAuthFlow.StartAsync(browser, connectionId);
        await using (var scope = application.Services.CreateAsyncScope())
        {
            var pending = await scope.ServiceProvider.GetRequiredService<IPendingAuthorizationRepository>().FindAsync(started.AuthorizationId, TestContext.Current.CancellationToken);
            Assert.IsType<PendingAuthorizationUse.Used>(pending!.Use(_clock.GetUtcNow().UtcDateTime));
            await scope.ServiceProvider.GetRequiredService<CretFlow.Api.Data.IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Act
        var withinLifetime = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        _clock.Advance(TimeSpan.FromMinutes(10));
        var pastLifetime = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);

        // Assert
        Assert.Equal("pending", withinLifetime.GetProperty("status").GetString());
        Assert.Equal("failed", pastLifetime.GetProperty("status").GetString());
        Assert.Equal("interrupted", pastLifetime.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Callback_ConnectionRemovedWhileTheRedemptionRuns_IsRefusedAndKeepsNoAccessToken()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
        var started = await OAuthFlow.StartAsync(browser, connectionId);
        var code = _tokenEndpoint.SignIn(started.AuthorizationUrl);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tokenEndpoint.Gate = gate;

        // Act
        var callback = OAuthFlow.CallbackAsync(browser, OAuthFlow.Query(code, started.State));
        await Eventually.WaitUntilAsync("the redemption at the token endpoint", () => _tokenEndpoint.RequestCount == 1);
        var removed = await browser.StatusAsync(HttpMethod.Delete, $"/api/connections/{connectionId}");
        gate.SetResult();
        using var redirect = await callback;

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, removed);
        Assert.Equal(OAuthFlow.ConnectionPage(connectionId, started.AuthorizationId), redirect.Headers.Location?.AbsoluteUri);
        Assert.Null(application.Services.GetRequiredService<AccessTokenCache>().Find(connectionId));
        Assert.Equal(HttpStatusCode.NotFound, await browser.StatusAsync(HttpMethod.Get, $"/api/connections/{connectionId}"));
    }

    [Fact]
    public async Task Callback_ValidStateWithoutSession_SendsTheBrowserToSignInAndRedeemsNothing()
    {
        // Arrange
        using var application = Application();
        using var owner = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(owner, _tokenEndpoint);
        var started = await OAuthFlow.StartAsync(owner, connectionId);
        var code = _tokenEndpoint.SignIn(started.AuthorizationUrl);
        using var anonymous = new Browser(application);
        anonymous.Cookies.Add(new Uri("https://localhost/"), new Cookie(AuthorizationRoutes.BrowserBindingCookieName, owner.Cookie(AuthorizationRoutes.BrowserBindingCookieName)));

        // Act
        using var redirect = await OAuthFlow.CallbackAsync(anonymous, OAuthFlow.Query(code, started.State));

        // Assert
        Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
        Assert.Equal(CretFlowApplication.PublicUrl, redirect.Headers.Location?.AbsoluteUri);
        Assert.Equal(0, _tokenEndpoint.RequestCount);
        Assert.Equal("pending", (await OAuthFlow.OutcomeAsync(owner, connectionId, started.AuthorizationId)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Callback_RequestLoggingAtInformation_LogsNeitherTheCodeNorTheState()
    {
        // Arrange
        using var application = Application()
            .WithSetting("Logging:LogLevel:Default", "Trace")
            .WithSetting("Logging:LogLevel:Microsoft.AspNetCore", "Information");
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
        var refused = await OAuthFlow.StartAsync(browser, connectionId);
        var refusedCode = _tokenEndpoint.SignIn(refused.AuthorizationUrl);
        using var otherBrowser = new Browser(application);
        await otherBrowser.SignInAsync();

        // Act
        using var foreign = await OAuthFlow.CallbackAsync(otherBrowser, OAuthFlow.Query(refusedCode, refused.State));
        var (completed, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
        using var replay = await OAuthFlow.CallbackAsync(browser, $"code=synthetic-authorization-code-replayed&state={completed.State}", "/cretflow/oauth/callback");
        redirect.Dispose();

        // Assert
        Assert.Contains(application.Logs.Entries, entry => entry.Category.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) && entry.Level == Microsoft.Extensions.Logging.LogLevel.Information);
        string[] forbidden = [refusedCode, refused.State, completed.State, .. _tokenEndpoint.IssuedAndReceivedValues, "synthetic-authorization-code-replayed"];
        foreach (var value in forbidden)
        {
            Assert.DoesNotContain(application.Logs.Entries, entry => entry.Message.Contains(value, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Completion_TokenResponseWithoutARequiredScope_IsRefusedNamingTheScopeAndStoresNoToken()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
        _tokenEndpoint.GrantedScopes = ["openid"];

        // Act
        var (started, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
        redirect.Dispose();

        // Assert
        Assert.Equal(OAuthFlow.ConnectionPage(connectionId, started.AuthorizationId), redirect.Headers.Location?.AbsoluteUri);
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        Assert.Equal("failed", outcome.GetProperty("status").GetString());
        Assert.Equal("scopeMissing", outcome.GetProperty("reason").GetString());
        Assert.Equal(SyntheticAuthorizationProfile.RequiredScope, outcome.GetProperty("detail").GetString());
        Assert.Contains(SyntheticAuthorizationProfile.RequiredScope, outcome.GetProperty("explanation").GetString(), StringComparison.Ordinal);
        Assert.Equal("pending", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
        Assert.Equal((null, OAuthFlow.ClientSecret), (ConnectionSeed.StoredValues(_directory, "Contoso").RefreshToken, Unprotected(application, ConnectionSeed.StoredValues(_directory, "Contoso").ClientSecret)));
    }

    [Fact]
    public async Task Callback_ProviderErrorForThisBrowser_RecordsTheCodeWithTheCatalogueAndRedeemsNothing()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
        var started = await OAuthFlow.StartAsync(browser, connectionId);

        // Act
        using var redirect = await OAuthFlow.CallbackAsync(browser, $"error=access_denied&error_description=The+owner+declined.&state={started.State}");

        // Assert
        Assert.Equal(OAuthFlow.ConnectionPage(connectionId, started.AuthorizationId), redirect.Headers.Location?.AbsoluteUri);
        Assert.Equal(0, _tokenEndpoint.RequestCount);
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        Assert.Equal("failed", outcome.GetProperty("status").GetString());
        Assert.Equal("providerError", outcome.GetProperty("reason").GetString());
        Assert.Equal("access_denied", outcome.GetProperty("providerCode").GetString());
        Assert.Equal("The owner declined.", outcome.GetProperty("description").GetString());
        Assert.Equal(SyntheticAuthorizationProfile.Explanation, outcome.GetProperty("explanation").GetString());
        Assert.Equal(SyntheticAuthorizationProfile.GuideSection, outcome.GetProperty("guideSection").GetString());
    }

    [Fact]
    public async Task Callback_RedemptionAnsweredWith503_IsNotRepeatedAndOffersToTryAgain()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
        _tokenEndpoint.AnswerNext(HttpStatusCode.ServiceUnavailable);

        // Act
        var (started, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
        redirect.Dispose();

        // Assert
        Assert.Equal(1, _tokenEndpoint.RequestCount);
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        Assert.Equal("providerUnavailable", outcome.GetProperty("reason").GetString());
        Assert.Equal("Try again.", outcome.GetProperty("action").GetString());
    }

    [Fact]
    public async Task Callback_RedemptionAnsweredWithAPlain403_IsNotRepeatedAndOffersToTryAgain()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
        _tokenEndpoint.AnswerNextWithBody(HttpStatusCode.Forbidden, "text/html", "<html><body>Blocked by a synthetic filter</body></html>");

        // Act
        var (started, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
        redirect.Dispose();

        // Assert
        Assert.Equal(1, _tokenEndpoint.RequestCount);
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        Assert.Equal("providerUnavailable", outcome.GetProperty("reason").GetString());
        Assert.Equal("Try again.", outcome.GetProperty("action").GetString());
        Assert.Equal("pending", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    // The token clients follow no redirect: the answer itself comes back, and a redirect is no token and no refusal.
    [Theory]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task Callback_RedemptionAnsweredWithARedirect_IsNotFollowedAndOffersToTryAgain(HttpStatusCode statusCode)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
        _tokenEndpoint.AnswerNextWithBody(statusCode, "text/html", "<html><body>Moved</body></html>");

        // Act
        var (started, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
        redirect.Dispose();

        // Assert
        Assert.Equal(1, _tokenEndpoint.RequestCount);
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        Assert.Equal("providerUnavailable", outcome.GetProperty("reason").GetString());
        Assert.Equal("pending", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task Reauthorization_OtherAccountWithNewAppDetails_IsRefusedAndLeavesTheConnectionAsItWas()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
        (await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId)).Redirect.Dispose();
        var before = ConnectionSeed.StoredValues(_directory, "Contoso");
        var connectionBefore = (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetRawText();
        _tokenEndpoint.AccountKey = "synthetic-account-2";
        _tokenEndpoint.ExpectSecret("client-1", "synthetic-client-secret-7");

        // Act
        var (started, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId, new { redirectChoice = "public", secret = "synthetic-client-secret-7", secretExpiresOn = "2028-01-31" });
        redirect.Dispose();

        // Assert
        Assert.Equal("accountMismatch", (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetProperty("reason").GetString());
        Assert.Equal(before, ConnectionSeed.StoredValues(_directory, "Contoso"));
        Assert.Equal(connectionBefore, (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetRawText());
    }

    [Fact]
    public async Task Reauthorization_SameAccountWithANewSecret_StoresTheNewSecretAndRefreshToken()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
        (await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId)).Redirect.Dispose();
        _tokenEndpoint.ExpectSecret("client-1", "synthetic-client-secret-7");

        // Act
        var (started, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId, new { redirectChoice = "public", secret = "synthetic-client-secret-7", secretExpiresOn = "2028-01-31" });
        redirect.Dispose();

        // Assert
        Assert.Equal("completed", (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetProperty("status").GetString());
        var stored = ConnectionSeed.StoredValues(_directory, "Contoso");
        Assert.Equal("synthetic-client-secret-7", Unprotected(application, stored.ClientSecret));
        Assert.Equal("synthetic-refresh-token-5", ConnectionSeed.Unprotect(application, CredentialKind.RefreshToken, stored.RefreshToken!));
        Assert.Equal("2028-01-31", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("secretExpiresOn").GetString());
    }

    [Fact]
    public async Task Completion_AccountThatAnotherConnectionOfTheSameClientHolds_IsRefusedPointingToIt()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var firstId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint, "Contoso");
        var secondId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint, "Contoso again");
        (await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, firstId)).Redirect.Dispose();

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
    public async Task Refresh_HeldWhileTheOwnerReauthorizesWithNewAppDetails_LosesItsSaveAndTheNewGrantRefreshesNext()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
        (await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId)).Redirect.Dispose();
        var source = application.Services.GetRequiredService<IAccessTokenSource>();
        _clock.Advance(TimeSpan.FromHours(1));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tokenEndpoint.Gate = gate;
        _tokenEndpoint.ExpectSecret("client-2", "synthetic-client-secret-8");
        var newAppDetails = new
        {
            redirectChoice = "public",
            providerSettings = new { clientId = "client-2", tenantId = "00000000-0000-0000-0000-000000000001", shape = "web", redirectChoice = "public" },
            secret = "synthetic-client-secret-8",
            secretExpiresOn = "2028-01-31",
        };

        // Act
        var heldRefresh = source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);
        await Eventually.WaitUntilAsync("the held refresh at the token endpoint", () => _tokenEndpoint.Requests.Count(request => request.GrantType == "refresh_token") == 1);
        _tokenEndpoint.Gate = null;
        var (reauthorization, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId, newAppDetails);
        redirect.Dispose();
        var newRefreshToken = ConnectionSeed.Unprotect(application, CredentialKind.RefreshToken, ConnectionSeed.StoredValues(_directory, "Contoso").RefreshToken!);
        gate.SetResult();
        var held = await heldRefresh;
        var storedAfterHeld = ConnectionSeed.Unprotect(application, CredentialKind.RefreshToken, ConnectionSeed.StoredValues(_directory, "Contoso").RefreshToken!);
        _clock.Advance(TimeSpan.FromHours(1));
        var next = await source.GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("completed", (await OAuthFlow.OutcomeAsync(browser, connectionId, reauthorization.AuthorizationId)).GetProperty("status").GetString());
        Assert.IsType<AccessTokenResult.TemporarilyUnavailable>(held);
        Assert.Equal(newRefreshToken, storedAfterHeld);
        Assert.IsType<AccessTokenResult.Issued>(next);
        var lastRefresh = _tokenEndpoint.Requests.Last(request => request.GrantType == "refresh_token");
        Assert.Equal("client-2", lastRefresh.Form["client_id"]);
        Assert.Equal(newRefreshToken, lastRefresh.Form["refresh_token"]);
        Assert.Equal("connected", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task Completion_TwoFirstCompletionsFromTwoBrowsers_OneWinsAndTheOtherIsRefusedToTryAgain()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        using var otherBrowser = new Browser(application);
        Assert.Equal(HttpStatusCode.NoContent, await otherBrowser.SignInAsync());
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
        var first = await OAuthFlow.StartAsync(browser, connectionId);
        var second = await OAuthFlow.StartAsync(otherBrowser, connectionId);
        var firstCode = _tokenEndpoint.SignIn(first.AuthorizationUrl, "synthetic-account-1");
        var secondCode = _tokenEndpoint.SignIn(second.AuthorizationUrl, "synthetic-account-2");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tokenEndpoint.Gate = gate;

        // Act
        var firstCallback = OAuthFlow.CallbackAsync(browser, OAuthFlow.Query(firstCode, first.State));
        var secondCallback = OAuthFlow.CallbackAsync(otherBrowser, OAuthFlow.Query(secondCode, second.State));
        await Eventually.WaitUntilAsync("both redemptions at the token endpoint", () => _tokenEndpoint.RequestCount == 2);
        gate.SetResult();
        using var firstRedirect = await firstCallback;
        using var secondRedirect = await secondCallback;

        // Assert
        Assert.Equal(OAuthFlow.ConnectionPage(connectionId, first.AuthorizationId), firstRedirect.Headers.Location?.AbsoluteUri);
        Assert.Equal(OAuthFlow.ConnectionPage(connectionId, second.AuthorizationId), secondRedirect.Headers.Location?.AbsoluteUri);
        var outcomes = new[]
        {
            (Account: "synthetic-account-1", Outcome: await OAuthFlow.OutcomeAsync(browser, connectionId, first.AuthorizationId)),
            (Account: "synthetic-account-2", Outcome: await OAuthFlow.OutcomeAsync(otherBrowser, connectionId, second.AuthorizationId)),
        };
        var winner = Assert.Single(outcomes, outcome => outcome.Outcome.GetProperty("status").GetString() == "completed");
        var loser = Assert.Single(outcomes, outcome => outcome.Outcome.GetProperty("status").GetString() == "failed");
        Assert.Equal("connectionChanged", loser.Outcome.GetProperty("reason").GetString());
        Assert.Equal("Try again.", loser.Outcome.GetProperty("action").GetString());
        Assert.Equal(winner.Account, StoredAccountKey("Contoso"));
    }

    [Theory]
    [InlineData("https://sign-in.contoso.example/authorize")]
    [InlineData("http://login.microsoftonline.com/synthetic/authorize")]
    [InlineData("https://login.microsoftonline.com:8443/synthetic/authorize")]
    [InlineData("https://accounts.google.com.example/authorize")]
    public async Task Start_ProfileWhoseSignInPageIsNotOnAnAuthorizationHost_FailsClosedWithoutPendingAuthorizationOrCookie(string authorizationEndpoint)
    {
        // Arrange
        using var application = new CretFlowApplication(_directory)
            .WithSyntheticProfiles(provider => new SyntheticAuthorizationProfile(provider) { AuthorizationEndpoint = new Uri(authorizationEndpoint) })
            .WithTokenEndpoint(_tokenEndpoint)
            .WithTimeProvider(_clock);
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/connections/{connectionId}/authorization", new { redirectChoice = "public" });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain(authorizationEndpoint, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Null(browser.Cookie(AuthorizationRoutes.BrowserBindingCookieName));
        Assert.Equal(0L, PendingAuthorizationCount());
        Assert.Equal(0, _tokenEndpoint.RequestCount);
    }

    [Fact]
    public async Task Start_UnknownConnectionOrNoRedirectChoice_IsRefused()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);

        // Act
        var unknown = await browser.StatusAsync(HttpMethod.Post, $"/api/connections/{Guid.NewGuid()}/authorization", new { redirectChoice = "public" });
        var noChoice = await browser.StatusAsync(HttpMethod.Post, $"/api/connections/{connectionId}/authorization", new { });
        var expiryWithoutSecret = await browser.StatusAsync(HttpMethod.Post, $"/api/connections/{connectionId}/authorization", new { redirectChoice = "public", secretExpiresOn = "2028-01-31" });
        var withoutToken = await WithoutAntiforgeryAsync(browser, connectionId);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, unknown);
        Assert.Equal(HttpStatusCode.BadRequest, noChoice);
        Assert.Equal(HttpStatusCode.BadRequest, expiryWithoutSecret);
        Assert.Equal(HttpStatusCode.BadRequest, withoutToken);
    }

    [Fact]
    public async Task OldAuthorizationsCleanup_AuthorizationOlderThan24Hours_IsDeleted()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint);
        var old = await OAuthFlow.StartAsync(browser, connectionId);
        _clock.Advance(TimeSpan.FromHours(23));
        var recent = await OAuthFlow.StartAsync(browser, connectionId);

        // Act
        _clock.Advance(TimeSpan.FromHours(1));

        // Assert
        await Eventually.WaitUntilAsync("the hourly clean-up of the old authorization", async cancellationToken =>
            await browser.StatusAsync(HttpMethod.Get, $"/api/connections/{connectionId}/authorization/{old.AuthorizationId}") == HttpStatusCode.NotFound);
        Assert.Equal("expired", (await OAuthFlow.OutcomeAsync(browser, connectionId, recent.AuthorizationId)).GetProperty("status").GetString());
    }

    private static async Task<HttpStatusCode> WithoutAntiforgeryAsync(Browser browser, Guid connectionId)
    {
        browser.SendsAntiforgeryToken = false;
        var status = await browser.StatusAsync(HttpMethod.Post, $"/api/connections/{connectionId}/authorization", new { redirectChoice = "public" });
        browser.SendsAntiforgeryToken = true;
        return status;
    }

    private long PendingAuthorizationCount()
    {
        using var connection = SqliteFile.Open(_directory.DatabasePath);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM PendingAuthorizations";
        return (long)command.ExecuteScalar()!;
    }

    private string? StoredAccountKey(string label)
    {
        using var connection = SqliteFile.Open(_directory.DatabasePath);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT AccountKey FROM Connections WHERE Label = $label";
        command.Parameters.AddWithValue("$label", label);
        return command.ExecuteScalar() as string;
    }

    private static string? Unprotected(CretFlowApplication application, string? protectedSecret) =>
        protectedSecret is null ? null : ConnectionSeed.Unprotect(application, CredentialKind.ClientSecret, protectedSecret);

    private CretFlowApplication Application() =>
        new CretFlowApplication(_directory).WithSyntheticProfiles().WithTokenEndpoint(_tokenEndpoint).WithTimeProvider(_clock);
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using CretFlow.Api.Connections;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Tests;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// Paste-back completion through the edge (S-014, REQ-006, REQ-054): the owner pastes the address the provider's
// redirect landed on, and the connection completes exactly as through the redirect endpoint, with the connectors' own
// profiles against fakes of Microsoft's and Google's token endpoints.
public sealed class PasteBackTests : IDisposable
{
    private const string PublicUrl = "https://cretflow.example.com";
    private const string TenantId = "00000000-0000-0000-0000-000000000001";
    private const string WebClientId = "00000000-0000-0000-0000-00000000000a";
    private const string PublicClientId = "00000000-0000-0000-0000-00000000000b";
    private const string ObjectId = "00000000-0000-0000-0000-000000000011";
    private const string AccountName = "alex@contoso.example";
    private const string LocalhostRedirect = "http://localhost/cretflow/oauth/callback";
    private const string PublicRedirect = "https://cretflow.example.com/oauth/callback";

    private const string NotAnAddress = "Paste the whole address from the browser's address bar, starting with http:// or https://.";
    private const string OtherAddress = "This is not the address CretFlow sent you to.";
    private const string NoResult = "The address has no sign-in result; copy it again after the page has failed to load.";
    private const string NoLongerValid = "This sign-in is no longer valid; start again.";
    private const string AlreadyUsed = "This sign-in was already used; start again.";

    private readonly TestDirectory _directory = new();
    private readonly TestDirectory _redirectDirectory = new();
    private readonly FakeTokenEndpoint _tokenEndpoint = MicrosoftTokenEndpoint();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    public void Dispose()
    {
        _directory.Dispose();
        _redirectDirectory.Dispose();
    }

    [Fact]
    public async Task Paste_MicrosoftMobileAndDesktopAddress_CompletesWithTheSameValuesAsTheRedirectEndpoint()
    {
        // Arrange
        var redirectTokenEndpoint = MicrosoftTokenEndpoint();
        using var redirectApplication = Application(_redirectDirectory, redirectTokenEndpoint);
        using var redirectBrowser = await Browser.WithOwnerAsync(redirectApplication);
        var (redirectConnectionId, redirectStarted, redirectCode) = await StartMobileAndDesktopAsync(redirectBrowser, redirectTokenEndpoint);
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (connectionId, started, code) = await StartMobileAndDesktopAsync(browser, _tokenEndpoint);

        // Act
        using var redirect = await OAuthFlow.CallbackAsync(redirectBrowser, OAuthFlow.Query(redirectCode, redirectStarted.State), "/cretflow/oauth/callback");
        using var pasted = await PasteAsync(browser, connectionId, $"{LocalhostRedirect}?{OAuthFlow.Query(code, started.State)}");

        // Assert
        Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
        Assert.Equal(HttpStatusCode.OK, pasted.StatusCode);
        Assert.Equal(LocalhostRedirect, started.Response.GetProperty("redirectUri").GetString());
        Assert.Equal("pasteBack", started.Response.GetProperty("completion").GetString());
        var pastedOutcome = await ReadAsync(pasted);
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        Assert.Equal(outcome.GetRawText(), pastedOutcome.GetRawText());
        Assert.Equal("completed", outcome.GetProperty("status").GetString());
        var redirectOutcome = await OAuthFlow.OutcomeAsync(redirectBrowser, redirectConnectionId, redirectStarted.AuthorizationId);
        Assert.Equal(WithoutIds(redirectOutcome), WithoutIds(outcome));
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal("connected", connection.GetProperty("state").GetString());
        Assert.Equal(AccountName, connection.GetProperty("accountName").GetString());
        Assert.Equal(WithoutIds(await OAuthFlow.ConnectionAsync(redirectBrowser, redirectConnectionId)), WithoutIds(connection));
        var redemption = Assert.Single(_tokenEndpoint.Requests);
        var redirectRedemption = Assert.Single(redirectTokenEndpoint.Requests);
        Assert.Equal(redirectRedemption.Address, redemption.Address);
        Assert.Equal(WithoutGrantValues(redirectRedemption.Form), WithoutGrantValues(redemption.Form));
        Assert.Equal(LocalhostRedirect, redemption.Form["redirect_uri"]);
        Assert.False(redemption.Form.ContainsKey("client_secret"));
        Assert.Equal(
            ConnectionSeed.Unprotect(redirectApplication, CredentialKind.RefreshToken, ConnectionSeed.StoredValues(_redirectDirectory, "Fabrikam").RefreshToken!),
            ConnectionSeed.Unprotect(application, CredentialKind.RefreshToken, ConnectionSeed.StoredValues(_directory, "Fabrikam").RefreshToken!));
    }

    [Fact]
    public async Task Paste_GoogleLocalhostAddress_CompletesTheConnection()
    {
        // Arrange
        var tokenEndpoint = GoogleAuthorizationTests.Google();
        using var application = Application(_directory, tokenEndpoint);
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await GoogleAuthorizationTests.CreateAsync(browser, tokenEndpoint);
        var started = await OAuthFlow.StartAsync(browser, connectionId, new { redirectChoice = "localhost" });
        var code = tokenEndpoint.SignIn(started.AuthorizationUrl);

        // Act
        using var pasted = await PasteAsync(browser, connectionId, $"{LocalhostRedirect}?{OAuthFlow.Query(code, started.State)}&scope=openid&authuser=0&prompt=consent");

        // Assert
        Assert.Equal(HttpStatusCode.OK, pasted.StatusCode);
        Assert.Equal("pasteBack", started.Response.GetProperty("completion").GetString());
        Assert.Equal("completed", (await ReadAsync(pasted)).GetProperty("status").GetString());
        var redemption = Assert.Single(tokenEndpoint.Requests);
        Assert.Equal("https://oauth2.googleapis.com/token", redemption.Address.AbsoluteUri);
        Assert.Equal(LocalhostRedirect, redemption.Form["redirect_uri"]);
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal("connected", connection.GetProperty("state").GetString());
        Assert.Equal(GoogleAuthorizationTests.AccountName, connection.GetProperty("accountName").GetString());
    }

    [Fact]
    public async Task Paste_MicrosoftWebPublicAddress_CompletesTheConnection()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (connectionId, started, code) = await StartWebAsync(browser);

        // Act
        using var pasted = await PasteAsync(browser, connectionId, $"{PublicRedirect}?{OAuthFlow.Query(code, started.State)}");

        // Assert
        Assert.Equal(HttpStatusCode.OK, pasted.StatusCode);
        Assert.Equal(PublicRedirect, started.Response.GetProperty("redirectUri").GetString());
        Assert.Equal("completed", (await ReadAsync(pasted)).GetProperty("status").GetString());
        Assert.Equal(OAuthFlow.ClientSecret, Assert.Single(_tokenEndpoint.Requests).Form["client_secret"]);
        Assert.Equal("connected", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    [Theory]
    [InlineData("https://cretflow.example.org/oauth/callback")]
    [InlineData("http://cretflow.example.com/oauth/callback")]
    [InlineData("http://localhost/cretflow/oauth/callback")]
    [InlineData("https://cretflow.example.com/cretflow/oauth/callback")]
    [InlineData("https://cretflow.example.com:8443/oauth/callback")]
    [InlineData("https://alex@cretflow.example.com/oauth/callback")]
    public async Task Paste_WebAuthorizationWithTheQueryOnAnotherAddress_IsRefusedAndRedeemsNothing(string address)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (connectionId, started, code) = await StartWebAsync(browser);
        var query = OAuthFlow.Query(code, started.State);

        // Act
        using var refused = await PasteAsync(browser, connectionId, $"{address}?{query}");
        using var completed = await PasteAsync(browser, connectionId, $"{PublicRedirect}?{query}");

        // Assert
        await AssertProblemAsync(refused, HttpStatusCode.BadRequest, "otherAddress", OtherAddress);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        Assert.Equal(1, _tokenEndpoint.RequestCount);
    }

    [Theory]
    [InlineData("https://localhost/cretflow/oauth/callback")]
    [InlineData("http://127.0.0.1/cretflow/oauth/callback")]
    [InlineData("http://localhost/oauth/callback")]
    [InlineData("https://cretflow.example.com/oauth/callback")]
    [InlineData("http://alex@localhost/cretflow/oauth/callback")]
    [InlineData("http://lоcalhost/cretflow/oauth/callback")]
    public async Task Paste_LocalhostAuthorizationWithTheQueryOnAnotherAddress_IsRefusedAndRedeemsNothing(string address)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (connectionId, started, code) = await StartMobileAndDesktopAsync(browser, _tokenEndpoint);
        var query = OAuthFlow.Query(code, started.State);

        // Act
        using var refused = await PasteAsync(browser, connectionId, $"{address}?{query}");
        using var completed = await PasteAsync(browser, connectionId, $"http://localhost:5180/cretflow/oauth/callback?{query}");

        // Assert
        await AssertProblemAsync(refused, HttpStatusCode.BadRequest, "otherAddress", OtherAddress);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        Assert.Equal(1, _tokenEndpoint.RequestCount);
    }

    [Fact]
    public async Task Paste_AddressThatIsNotThisAuthorizations_AnswersTheSameForItsOwnStateAndAnUnknownOne()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (connectionId, started, code) = await StartMobileAndDesktopAsync(browser, _tokenEndpoint);

        // Act
        using var ownState = await PasteAsync(browser, connectionId, $"{PublicRedirect}?{OAuthFlow.Query(code, started.State)}");
        using var unknownState = await PasteAsync(browser, connectionId, $"{PublicRedirect}?{OAuthFlow.Query(code, "synthetic-unknown-state-1")}");

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, ownState.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknownState.StatusCode);
        Assert.Equal(WithoutIds(await ReadAsync(ownState)), WithoutIds(await ReadAsync(unknownState)));
        Assert.DoesNotContain(application.Logs.Entries, entry => entry.Message.StartsWith("An authorization answer was refused", StringComparison.Ordinal));
        Assert.Equal(0, _tokenEndpoint.RequestCount);
    }

    [Fact]
    public async Task Paste_ConnectionMovedToThePublicRedirectAfterTheStart_IsComparedWithTheRedirectTheAuthorizationStartedWith()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (connectionId, started, code) = await StartMobileAndDesktopAsync(browser, _tokenEndpoint);
        _tokenEndpoint.ExpectSecret(PublicClientId, OAuthFlow.ClientSecret);
        using var otherBrowser = new Browser(application);
        Assert.Equal(HttpStatusCode.NoContent, await otherBrowser.SignInAsync());
        var (webStart, webRedirect) = await OAuthFlow.AuthorizeAsync(
            otherBrowser,
            _tokenEndpoint,
            connectionId,
            new { redirectChoice = "public", providerSettings = new { clientId = PublicClientId, tenantId = TenantId, shape = "web", redirectChoice = "public" }, secret = OAuthFlow.ClientSecret });
        webRedirect.Dispose();
        var query = OAuthFlow.Query(code, started.State);

        // Act
        using var refused = await PasteAsync(browser, connectionId, $"{PublicRedirect}?{query}");
        using var accepted = await PasteAsync(browser, connectionId, $"{LocalhostRedirect}?{query}");

        // Assert
        Assert.Equal(PublicRedirect, webStart.Response.GetProperty("redirectUri").GetString());
        Assert.Equal("completed", (await OAuthFlow.OutcomeAsync(browser, connectionId, webStart.AuthorizationId)).GetProperty("status").GetString());
        await AssertProblemAsync(refused, HttpStatusCode.BadRequest, "otherAddress", OtherAddress);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal(2, _tokenEndpoint.RequestCount);
        Assert.Equal(LocalhostRedirect, _tokenEndpoint.Requests[1].Form["redirect_uri"]);
    }

    [Fact]
    public async Task Paste_StateFromAnotherBrowser_RedeemsNothingAndAsksToStartAgain()
    {
        // Arrange
        using var application = Application();
        using var owner = await Browser.WithOwnerAsync(application);
        var (connectionId, started, code) = await StartMobileAndDesktopAsync(owner, _tokenEndpoint);
        using var otherBrowser = new Browser(application);
        Assert.Equal(HttpStatusCode.NoContent, await otherBrowser.SignInAsync());
        using var browserWithItsOwnStart = new Browser(application);
        Assert.Equal(HttpStatusCode.NoContent, await browserWithItsOwnStart.SignInAsync());
        await OAuthFlow.StartAsync(browserWithItsOwnStart, connectionId, new { redirectChoice = "localhost" });
        var address = $"{LocalhostRedirect}?{OAuthFlow.Query(code, started.State)}";

        // Act
        using var withoutStart = await PasteAsync(otherBrowser, connectionId, address);
        using var withItsOwnStart = await PasteAsync(browserWithItsOwnStart, connectionId, address);

        // Assert
        await AssertProblemAsync(withoutStart, HttpStatusCode.Conflict, "noLongerValid", NoLongerValid);
        await AssertProblemAsync(withItsOwnStart, HttpStatusCode.Conflict, "noLongerValid", NoLongerValid);
        Assert.Equal(0, _tokenEndpoint.RequestCount);
        Assert.Equal("pending", (await OAuthFlow.OutcomeAsync(owner, connectionId, started.AuthorizationId)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Paste_StateOlderThanTenMinutes_RedeemsNothingAndAsksToStartAgain()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (connectionId, started, code) = await StartMobileAndDesktopAsync(browser, _tokenEndpoint);
        _clock.Advance(TimeSpan.FromMinutes(10));

        // Act
        using var pasted = await PasteAsync(browser, connectionId, $"{LocalhostRedirect}?{OAuthFlow.Query(code, started.State)}");

        // Assert
        await AssertProblemAsync(pasted, HttpStatusCode.Conflict, "noLongerValid", NoLongerValid);
        Assert.Equal(0, _tokenEndpoint.RequestCount);
        Assert.Equal("expired", (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Paste_StateOfAnotherConnectionsAuthorization_RedeemsNothingAndAsksToStartAgain()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (otherConnectionId, otherStarted, otherCode) = await StartMobileAndDesktopAsync(browser, _tokenEndpoint);
        var connectionId = await ConnectionEndpointsTests.CreateAsync(browser, MobileAndDesktop("Northwind Traders"));
        var started = await OAuthFlow.StartAsync(browser, connectionId, new { redirectChoice = "localhost" });
        var otherAddress = $"{LocalhostRedirect}?{OAuthFlow.Query(otherCode, otherStarted.State)}";

        // Act
        using var pastedHere = await PasteAsync(browser, connectionId, otherAddress);
        using var pastedOnItsOwn = await PasteAsync(browser, otherConnectionId, otherAddress);

        // Assert
        await AssertProblemAsync(pastedHere, HttpStatusCode.Conflict, "noLongerValid", NoLongerValid);
        await AssertProblemAsync(pastedOnItsOwn, HttpStatusCode.Conflict, "noLongerValid", NoLongerValid);
        Assert.Equal(0, _tokenEndpoint.RequestCount);
        Assert.Equal("pending", (await OAuthFlow.OutcomeAsync(browser, otherConnectionId, otherStarted.AuthorizationId)).GetProperty("status").GetString());
        Assert.Equal("pending", (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Paste_ProviderErrorAccessDenied_ShowsTheErrorWithItsExplanationAndRedeemsNothing()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (connectionId, started, _) = await StartMobileAndDesktopAsync(browser, _tokenEndpoint);

        // Act
        using var pasted = await PasteAsync(
            browser,
            connectionId,
            $"{LocalhostRedirect}?error=access_denied&error_description={Uri.EscapeDataString("AADSTS65004: The user declined to consent.")}&state={started.State}");

        // Assert
        Assert.Equal(HttpStatusCode.OK, pasted.StatusCode);
        var outcome = await ReadAsync(pasted);
        Assert.Equal("failed", outcome.GetProperty("status").GetString());
        Assert.Equal("providerError", outcome.GetProperty("reason").GetString());
        Assert.Equal("AADSTS65004", outcome.GetProperty("providerCode").GetString());
        Assert.Equal("access_denied", outcome.GetProperty("providerError").GetString());
        Assert.Equal("AADSTS65004: The user declined to consent.", outcome.GetProperty("description").GetString());
        Assert.False(string.IsNullOrWhiteSpace(outcome.GetProperty("explanation").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(outcome.GetProperty("action").GetString()));
        Assert.Equal(outcome.GetRawText(), (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetRawText());
        Assert.Equal(0, _tokenEndpoint.RequestCount);
        Assert.Equal("pending", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task Paste_SameAddressTwice_RefusesTheSecondAsAlreadyUsedAfterOneTokenRequest()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (connectionId, started, code) = await StartMobileAndDesktopAsync(browser, _tokenEndpoint);
        var address = $"{LocalhostRedirect}?{OAuthFlow.Query(code, started.State)}";

        // Act
        using var first = await PasteAsync(browser, connectionId, address);
        using var second = await PasteAsync(browser, connectionId, address);

        // Assert
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await AssertProblemAsync(second, HttpStatusCode.Conflict, "alreadyUsed", AlreadyUsed);
        Assert.Equal(1, _tokenEndpoint.RequestCount);
    }

    [Fact]
    public async Task Paste_SecondPasteWhileTheFirstRedemptionRuns_IsRefusedAsUsedBeforeTheTokenAnswers()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (connectionId, started, code) = await StartMobileAndDesktopAsync(browser, _tokenEndpoint);
        var address = $"{LocalhostRedirect}?{OAuthFlow.Query(code, started.State)}";
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tokenEndpoint.Gate = gate;

        // Act
        var first = PasteAsync(browser, connectionId, address);
        await Eventually.WaitUntilAsync("the first redemption at the token endpoint", () => _tokenEndpoint.RequestCount == 1);
        using var second = await PasteAsync(browser, connectionId, address);
        gate.SetResult();
        using var completed = await first;

        // Assert
        await AssertProblemAsync(second, HttpStatusCode.Conflict, "alreadyUsed", AlreadyUsed);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        Assert.Equal(1, _tokenEndpoint.RequestCount);
    }

    [Fact]
    public async Task Paste_BrowserLeavesWhileTheRedemptionRuns_CompletesTheConnectionAnyway()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (connectionId, started, code) = await StartMobileAndDesktopAsync(browser, _tokenEndpoint);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tokenEndpoint.Gate = gate;
        using var leaving = new CancellationTokenSource();

        // Act
        var paste = browser.SendAsync(HttpMethod.Post, Path(connectionId), new { address = $"{LocalhostRedirect}?{OAuthFlow.Query(code, started.State)}" }, leaving.Token);
        await Eventually.WaitUntilAsync("the redemption at the token endpoint", () => _tokenEndpoint.RequestCount == 1);
        await leaving.CancelAsync();
        gate.SetResult();
        var left = await Record.ExceptionAsync(() => paste);
        await Eventually.WaitUntilAsync("the stored refresh token", () => ConnectionSeed.StoredValues(_directory, "Fabrikam").RefreshToken is not null);

        // Assert
        Assert.IsAssignableFrom<OperationCanceledException>(left);
        Assert.Equal("completed", (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetProperty("status").GetString());
        Assert.Equal("connected", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    [Theory]
    [InlineData("hello", "notAnAddress", NotAnAddress)]
    [InlineData("http://localhost/cretflow/oauth/callback", "noResult", NoResult)]
    [InlineData("https://cretflow.example.com/oauth/callback?code=x&state=y", "otherAddress", OtherAddress)]
    public async Task Paste_TextThatIsNotASignInResult_SaysWhatWasExpected(string address, string reason, string detail)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (connectionId, started, _) = await StartMobileAndDesktopAsync(browser, _tokenEndpoint);

        // Act
        using var pasted = await PasteAsync(browser, connectionId, address);

        // Assert
        await AssertProblemAsync(pasted, HttpStatusCode.BadRequest, reason, detail);
        Assert.Equal(0, _tokenEndpoint.RequestCount);
        Assert.Equal("pending", (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Paste_HostileAddresses_AreRefusedWithoutAnErrorAndRedeemNothing()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (connectionId, started, code) = await StartMobileAndDesktopAsync(browser, _tokenEndpoint);
        var state = started.State;
        (string Address, HttpStatusCode Status, string Reason)[] cases =
        [
            ("", HttpStatusCode.BadRequest, "notAnAddress"),
            ($"{LocalhostRedirect}?code={code}\u0000&state={state}", HttpStatusCode.BadRequest, "notAnAddress"),
            ($"{LocalhostRedirect}?code={code}\r\n&state={state}", HttpStatusCode.BadRequest, "notAnAddress"),
            ($"http://[::1/cretflow/oauth/callback?code={code}&state={state}", HttpStatusCode.BadRequest, "notAnAddress"),
            ($"http://localhost:99999/cretflow/oauth/callback?code={code}&state={state}", HttpStatusCode.BadRequest, "notAnAddress"),
            ($"http://alex@localhost/cretflow/oauth/callback?code={code}&state={state}", HttpStatusCode.BadRequest, "otherAddress"),
            ($"http://xn--lcalhost-9bh/cretflow/oauth/callback?code={code}&state={state}", HttpStatusCode.BadRequest, "otherAddress"),
            ($"{LocalhostRedirect}?code={code}&code={code}&state={state}", HttpStatusCode.BadRequest, "noResult"),
            ($"{LocalhostRedirect}?code={code}&state={state}&state={state}", HttpStatusCode.BadRequest, "noResult"),
            ($"{LocalhostRedirect}?error=access_denied&error=access_denied&state={state}", HttpStatusCode.BadRequest, "noResult"),
            ($"{LocalhostRedirect}#code={code}&state={state}", HttpStatusCode.BadRequest, "noResult"),
            ($"{LocalhostRedirect}?code={code}", HttpStatusCode.Conflict, "noLongerValid"),
            ($"{LocalhostRedirect}?code=%zz&state=%", HttpStatusCode.Conflict, "noLongerValid"),
            ($"{LocalhostRedirect}?code={code}&state=%E0%A4%A", HttpStatusCode.Conflict, "noLongerValid"),
            ($"{LocalhostRedirect}?code={code}&state=\ud800", HttpStatusCode.Conflict, "noLongerValid"),
            ($"{LocalhostRedirect}?code={code}&state={new string('s', PastedAddress.MaximumLength - LocalhostRedirect.Length - code.Length - 13)}", HttpStatusCode.Conflict, "noLongerValid"),
        ];

        // Act
        var answers = new List<(HttpStatusCode Status, string? Reason)>();
        foreach (var (address, _, _) in cases)
        {
            using var pasted = await PasteAsync(browser, connectionId, address);
            answers.Add((pasted.StatusCode, (await ReadAsync(pasted)).GetProperty("reason").GetString()));
        }

        using var tooLong = await PasteAsync(browser, connectionId, $"{LocalhostRedirect}?code={code}&state={new string('s', PastedAddress.MaximumLength)}");

        // Assert
        Assert.Equal(cases.Select(item => (item.Status, (string?)item.Reason)), answers);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.True((await ReadAsync(tooLong)).GetProperty("errors").TryGetProperty("address", out _));
        Assert.Equal(0, _tokenEndpoint.RequestCount);
        Assert.Equal("pending", (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Paste_WithoutTheOwnersSession_IsRefusedAndRedeemsNothing()
    {
        // Arrange
        using var application = Application();
        using var owner = await Browser.WithOwnerAsync(application);
        var (connectionId, started, code) = await StartMobileAndDesktopAsync(owner, _tokenEndpoint);
        using var browser = new Browser(application);
        await browser.StatusAsync(HttpMethod.Get, "/api/session");
        var binding = Assert.Single(owner.Cookies.GetAllCookies(), cookie => cookie.Name == AuthorizationRoutes.BrowserBindingCookieName);
        browser.Cookies.Add(new Cookie(binding.Name, binding.Value, binding.Path, binding.Domain));

        // Act
        using var pasted = await PasteAsync(browser, connectionId, $"{LocalhostRedirect}?{OAuthFlow.Query(code, started.State)}");

        // Assert
        Assert.Null(browser.Cookie(Access.AccessServiceCollectionExtensions.SessionCookieName));
        Assert.NotNull(browser.Cookie("XSRF-TOKEN"));
        Assert.Equal(HttpStatusCode.Unauthorized, pasted.StatusCode);
        Assert.Equal(0, _tokenEndpoint.RequestCount);
        Assert.Equal("pending", (await OAuthFlow.OutcomeAsync(owner, connectionId, started.AuthorizationId)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Paste_WithoutTheAntiforgeryToken_IsRefusedAndRedeemsNothing()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (connectionId, started, code) = await StartMobileAndDesktopAsync(browser, _tokenEndpoint);
        browser.SendsAntiforgeryToken = false;

        // Act
        using var pasted = await PasteAsync(browser, connectionId, $"{LocalhostRedirect}?{OAuthFlow.Query(code, started.State)}");

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, pasted.StatusCode);
        Assert.Equal(0, _tokenEndpoint.RequestCount);
        Assert.Equal("pending", (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Paste_WithoutTheBindingCookie_IsRefusedAndRedeemsNothing()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (connectionId, started, code) = await StartMobileAndDesktopAsync(browser, _tokenEndpoint);
        Assert.Single(browser.Cookies.GetAllCookies(), cookie => cookie.Name == AuthorizationRoutes.BrowserBindingCookieName).Expired = true;

        // Act
        using var pasted = await PasteAsync(browser, connectionId, $"{LocalhostRedirect}?{OAuthFlow.Query(code, started.State)}");

        // Assert
        await AssertProblemAsync(pasted, HttpStatusCode.Conflict, "noLongerValid", NoLongerValid);
        Assert.Equal(0, _tokenEndpoint.RequestCount);
        Assert.Equal("pending", (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Redirect_CretFlowAtLocalhost_SendsTheMobileAndDesktopAuthorizationToItsPortAndCompletesWithoutAPaste()
    {
        // Arrange
        using var application = Application().WithSetting("CRETFLOW_PUBLIC_URL", "http://localhost:5180");
        using var browser = await Browser.WithOwnerAsync(application);
        _tokenEndpoint.ExpectSecret(PublicClientId, clientSecret: null);
        var connectionId = await ConnectionEndpointsTests.CreateAsync(browser, MobileAndDesktop());

        // Act
        var started = await OAuthFlow.StartAsync(browser, connectionId, new { redirectChoice = "localhost" });
        var code = _tokenEndpoint.SignIn(started.AuthorizationUrl);
        var redirectUri = new Uri(started.Response.GetProperty("redirectUri").GetString()!);
        using var redirect = await browser.SendAsync(HttpMethod.Get, $"{redirectUri.AbsolutePath}?{OAuthFlow.Query(code, started.State)}");

        // Assert
        Assert.Equal("http://localhost:5180/cretflow/oauth/callback", redirectUri.AbsoluteUri);
        Assert.Equal("automatic", started.Response.GetProperty("completion").GetString());
        Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
        Assert.Equal($"http://localhost:5180/connections/{connectionId}?authorization={started.AuthorizationId}", redirect.Headers.Location?.AbsoluteUri);
        Assert.Equal("http://localhost:5180/cretflow/oauth/callback", Assert.Single(_tokenEndpoint.Requests).Form["redirect_uri"]);
        Assert.Equal("completed", (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetProperty("status").GetString());
        Assert.Equal("connected", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task Paste_AfterTheProviderExpiredTheCode_ExplainsThatTheSignInCodeExpired()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (connectionId, started, code) = await StartMobileAndDesktopAsync(browser, _tokenEndpoint);
        _clock.Advance(TimeSpan.FromMinutes(2));
        _tokenEndpoint.ExpireCode(code);

        // Act
        using var pasted = await PasteAsync(browser, connectionId, $"{LocalhostRedirect}?{OAuthFlow.Query(code, started.State)}");

        // Assert
        Assert.Equal(HttpStatusCode.OK, pasted.StatusCode);
        var outcome = await ReadAsync(pasted);
        Assert.Equal("failed", outcome.GetProperty("status").GetString());
        Assert.Equal("providerError", outcome.GetProperty("reason").GetString());
        Assert.Equal("invalid_grant", outcome.GetProperty("providerError").GetString());
        Assert.Equal("The sign-in code expired or was already used. Codes last about a minute.", outcome.GetProperty("explanation").GetString());
        Assert.Equal("Sign in again.", outcome.GetProperty("action").GetString());
        Assert.Equal(1, _tokenEndpoint.RequestCount);
        Assert.Equal("pending", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task Paste_LoggingAtTrace_NoLogEntryOrResponseHoldsTheAddressItsCodeOrItsState()
    {
        // Arrange
        var capture = new ResponseCapture();
        using var application = Application()
            .WithSetting("Logging:LogLevel:Default", "Trace")
            .WithSetting("Logging:LogLevel:Microsoft.AspNetCore", "Trace")
            .WithSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore", "Trace")
            .WithSetting("Logging:LogLevel:System.Net.Http", "Trace");
        using var browser = await Browser.WithOwnerAsync(application, capture);
        var (connectionId, started, code) = await StartMobileAndDesktopAsync(browser, _tokenEndpoint);
        var foreignState = "synthetic-foreign-state-1";
        var foreignCode = "synthetic-foreign-code-1";
        var address = $"{LocalhostRedirect}?{OAuthFlow.Query(code, started.State)}";
        string[] refusedAddresses =
        [
            $"{PublicRedirect}?{OAuthFlow.Query(foreignCode, foreignState)}",
            $"{LocalhostRedirect}?code={foreignCode}&code={foreignCode}&state={foreignState}",
            $"{LocalhostRedirect}?{OAuthFlow.Query(foreignCode, foreignState)}",
            $"{LocalhostRedirect}?code={foreignCode}\u0000&state={foreignState}",
            $"{LocalhostRedirect}?code={foreignCode}",
        ];

        // Act
        foreach (var refusedAddress in refusedAddresses)
        {
            (await PasteAsync(browser, connectionId, refusedAddress)).Dispose();
        }

        (await PasteAsync(browser, connectionId, address)).Dispose();
        (await PasteAsync(browser, connectionId, address)).Dispose();
        var (otherConnectionId, otherStarted, _) = await StartMobileAndDesktopAsync(browser, _tokenEndpoint, "Northwind Traders");
        (await PasteAsync(browser, otherConnectionId, $"{LocalhostRedirect}?error=access_denied&error_description=Declined&state={otherStarted.State}")).Dispose();

        // Assert
        Assert.Equal("connected", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
        Assert.Contains(application.Logs.Entries, entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Trace);
        Assert.Contains(application.Logs.Entries, entry => entry.Message.StartsWith("A pasted address for connection", StringComparison.Ordinal));
        string[] forbidden = [address, code, started.State, Uri.EscapeDataString(started.State), otherStarted.State, foreignCode, foreignState, .. _tokenEndpoint.IssuedAndReceivedValues];

        // The start answers the authorization URL with its state, as it must; every other response is searched.
        var responses = capture.Responses
            .Where(response => !response.StartsWith("POST ", StringComparison.Ordinal) || !response[..response.IndexOf('\n', StringComparison.Ordinal)].Contains("/authorization ", StringComparison.Ordinal))
            .Select(response => response[(response.IndexOf('\n', StringComparison.Ordinal) + 1)..])
            .ToList();
        Assert.Contains(capture.Responses, response => response.Contains("/authorization/complete ", StringComparison.Ordinal));
        foreach (var value in forbidden)
        {
            Assert.False(responses.Any(response => response.Contains(value, StringComparison.Ordinal)), $"A response holds forbidden value {Array.IndexOf(forbidden, value)}.");
            var logged = application.Logs.Entries.FirstOrDefault(entry => entry.Message.Contains(value, StringComparison.Ordinal) || entry.Exception?.ToString().Contains(value, StringComparison.Ordinal) == true);
            Assert.True(logged is null, $"A log entry of {logged?.Category} holds forbidden value {Array.IndexOf(forbidden, value)}.");
        }
    }

    [Fact]
    public void ToString_RequestAndAnswerOfAPaste_ShowNeitherTheAddressNorTheCodeNorTheState()
    {
        // Arrange
        var address = "http://localhost/cretflow/oauth/callback?code=synthetic-code-1&state=synthetic-state-1";
        var request = new CompletePastedAuthorizationRequest(address);
        var answer = PastedAddress.ReadAnswer(PastedAddress.Parse(address)!)!;

        // Act
        var texts = new[] { request.ToString(), answer.ToString() };

        // Assert
        Assert.All(texts, text => Assert.DoesNotContain("synthetic", text, StringComparison.Ordinal));
    }

    private static FakeTokenEndpoint MicrosoftTokenEndpoint()
    {
        return new FakeTokenEndpoint
        {
            AccountKey = ObjectId,
            GrantedScopes = ["openid", "profile", "https://graph.microsoft.com/Calendars.ReadBasic"],
            IdTokens = (clientId, accountKey) => SyntheticIdToken.Microsoft(TenantId, accountKey, clientId, AccountName),
        };
    }

    private static object MobileAndDesktop(string label = "Fabrikam") => new
    {
        label,
        provider = "microsoft365",
        providerSettings = new { clientId = PublicClientId, tenantId = TenantId, shape = "public", redirectChoice = "localhost" },
    };

    private static string Path(Guid connectionId) => $"/api/connections/{connectionId}/authorization/complete";

    private static async Task<HttpResponseMessage> PasteAsync(Browser browser, Guid connectionId, string address) =>
        await browser.SendAsync(HttpMethod.Post, Path(connectionId), new { address });

    private static async Task<(Guid ConnectionId, BrowserAuthorization Started, string Code)> StartMobileAndDesktopAsync(Browser browser, FakeTokenEndpoint tokenEndpoint, string label = "Fabrikam")
    {
        tokenEndpoint.ExpectSecret(PublicClientId, clientSecret: null);
        var connectionId = await ConnectionEndpointsTests.CreateAsync(browser, MobileAndDesktop(label));
        var started = await OAuthFlow.StartAsync(browser, connectionId, new { redirectChoice = "localhost" });
        return (connectionId, started, tokenEndpoint.SignIn(started.AuthorizationUrl));
    }

    private async Task<(Guid ConnectionId, BrowserAuthorization Started, string Code)> StartWebAsync(Browser browser)
    {
        _tokenEndpoint.ExpectSecret(WebClientId, OAuthFlow.ClientSecret);
        var connectionId = await ConnectionEndpointsTests.CreateAsync(browser, new
        {
            label = "Contoso",
            provider = "microsoft365",
            providerSettings = new { clientId = WebClientId, tenantId = TenantId, shape = "web", redirectChoice = "public" },
            secret = OAuthFlow.ClientSecret,
        });
        var started = await OAuthFlow.StartAsync(browser, connectionId);
        return (connectionId, started, _tokenEndpoint.SignIn(started.AuthorizationUrl));
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string reason, string detail)
    {
        Assert.Equal(status, response.StatusCode);
        var problem = await ReadAsync(response);
        Assert.Equal(reason, problem.GetProperty("reason").GetString());
        Assert.Equal(detail, problem.GetProperty("detail").GetString());
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

    private static string WithoutIds(JsonElement element)
    {
        var node = JsonNode.Parse(element.GetRawText())!.AsObject();
        foreach (var name in new[] { "id", "authorizationId", "connectionId", "traceId" })
        {
            node.Remove(name);
        }

        return node.ToJsonString();
    }

    private static Dictionary<string, string> WithoutGrantValues(IReadOnlyDictionary<string, string> form) =>
        form.Where(pair => pair.Key is not ("code" or "code_verifier")).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

    private CretFlowApplication Application() => Application(_directory, _tokenEndpoint);

    private CretFlowApplication Application(TestDirectory directory, FakeTokenEndpoint tokenEndpoint) =>
        new CretFlowApplication(directory).WithTokenEndpoint(tokenEndpoint).WithTimeProvider(_clock).WithSetting("CRETFLOW_PUBLIC_URL", PublicUrl);
}

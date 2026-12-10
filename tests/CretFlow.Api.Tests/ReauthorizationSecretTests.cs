using System.Net;
using CretFlow.Api.Connections;
using CretFlow.Connectors.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// What a re-authorization that changes app details does with the client secret (REQ-011, REQ-012, S-043): a new secret
// is stored when it completes, no secret removes the stored one, and keeping the secret means the secret and expiry date
// that are stored when it completes, so a secret replaced while the sign-in was open stays.
public sealed class ReauthorizationSecretTests : IDisposable
{
    private const string Label = "Contoso";
    private const string ClientId = "client-1";
    private const string ReplacedSecret = "synthetic-client-secret-7";
    private const string ReplacedExpiry = "2028-01-31";
    private const string NewSecret = "synthetic-client-secret-8";
    private const string NewExpiry = "2028-03-31";

    private readonly TestDirectory _directory = new();
    private readonly FakeTokenEndpoint _tokenEndpoint = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    public void Dispose() => _directory.Dispose();

    // REQ-011, third scenario; REQ-012, second scenario.
    [Fact]
    public async Task Reauthorization_KeepingTheSecretWhileTheOwnerReplacesIt_RedeemsWithAndKeepsTheReplacedSecret()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser);
        var started = await OAuthFlow.StartAsync(browser, connectionId, new { redirectChoice = "localhost" });
        var code = _tokenEndpoint.SignIn(started.AuthorizationUrl);
        Assert.Equal(HttpStatusCode.NoContent, await ReplaceSecretAsync(browser, connectionId));

        // Act
        (await OAuthFlow.CallbackAsync(browser, OAuthFlow.Query(code, started.State))).Dispose();
        _clock.Advance(TimeSpan.FromHours(1));
        var refreshed = await application.Services.GetRequiredService<IAccessTokenSource>().GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("completed", (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetProperty("status").GetString());
        var redemption = _tokenEndpoint.Requests.Last(request => request.GrantType == "authorization_code");
        Assert.Equal(ReplacedSecret, redemption.Form["client_secret"]);
        Assert.Equal(ReplacedSecret, StoredSecret(application));
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal(ReplacedExpiry, connection.GetProperty("secretExpiresOn").GetString());
        Assert.Equal("connected", connection.GetProperty("state").GetString());
        Assert.Equal("localhost", connection.GetProperty("providerSettings").GetProperty("redirectChoice").GetString());
        Assert.IsType<AccessTokenResult.Issued>(refreshed);
        Assert.Equal(ReplacedSecret, _tokenEndpoint.Requests.Last(request => request.GrantType == "refresh_token").Form["client_secret"]);
    }

    [Fact]
    public async Task Reauthorization_KeepingTheSecretWithoutAReplacement_CompletesWithTheStoredSecret()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser);

        // Act
        var (started, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId, new { redirectChoice = "localhost" });
        redirect.Dispose();

        // Assert
        Assert.Equal("completed", (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetProperty("status").GetString());
        Assert.Equal(OAuthFlow.ClientSecret, _tokenEndpoint.Requests.Last(request => request.GrantType == "authorization_code").Form["client_secret"]);
        Assert.Equal(OAuthFlow.ClientSecret, StoredSecret(application));
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal("2027-06-30", connection.GetProperty("secretExpiresOn").GetString());
        Assert.Equal("localhost", connection.GetProperty("providerSettings").GetProperty("redirectChoice").GetString());
    }

    // Unchanged on purpose: the owner entered both secrets, and the one stored is the one the provider just accepted.
    [Fact]
    public async Task Reauthorization_WithANewSecret_StoresItAndItsDateAlsoAfterAReplacementInBetween()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser);
        var started = await OAuthFlow.StartAsync(browser, connectionId, new { redirectChoice = "public", secret = NewSecret, secretExpiresOn = NewExpiry });
        var code = _tokenEndpoint.SignIn(started.AuthorizationUrl);
        Assert.Equal(HttpStatusCode.NoContent, await ReplaceSecretAsync(browser, connectionId));
        _tokenEndpoint.ExpectSecret(ClientId, NewSecret);

        // Act
        (await OAuthFlow.CallbackAsync(browser, OAuthFlow.Query(code, started.State))).Dispose();

        // Assert
        Assert.Equal("completed", (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetProperty("status").GetString());
        Assert.Equal(NewSecret, _tokenEndpoint.Requests.Last(request => request.GrantType == "authorization_code").Form["client_secret"]);
        Assert.Equal(NewSecret, StoredSecret(application));
        Assert.Equal(NewExpiry, (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("secretExpiresOn").GetString());
    }

    [Fact]
    public async Task Reauthorization_TowardsMobileAndDesktop_RemovesTheSecretAndItsDate()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser);
        _tokenEndpoint.ExpectSecret(ClientId, clientSecret: null);

        // Act
        var (started, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId, MobileAndDesktop);
        redirect.Dispose();

        // Assert
        Assert.Equal("completed", (await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId)).GetProperty("status").GetString());
        Assert.False(_tokenEndpoint.Requests.Last(request => request.GrantType == "authorization_code").Form.ContainsKey("client_secret"));
        Assert.Null(ConnectionSeed.StoredValues(_directory, Label).ClientSecret);
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.False(connection.GetProperty("secretSet").GetBoolean());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, connection.GetProperty("secretExpiresOn").ValueKind);
        Assert.Equal("public", connection.GetProperty("providerSettings").GetProperty("shape").GetString());
    }

    // Two browsers, since each start binds the authorization to the browser that started it.
    [Fact]
    public async Task Reauthorization_KeepingTheSecretAfterAnotherRemovedIt_FailsAndLeavesTheConnectionAsTheOtherMadeIt()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        using var otherBrowser = new Browser(application);
        Assert.Equal(HttpStatusCode.NoContent, await otherBrowser.SignInAsync());
        var connectionId = await ConnectedAsync(browser);
        var keeping = await OAuthFlow.StartAsync(browser, connectionId, new { redirectChoice = "localhost" });
        var keepingCode = _tokenEndpoint.SignIn(keeping.AuthorizationUrl);
        _tokenEndpoint.ExpectSecret(ClientId, clientSecret: null);
        var (removing, removingRedirect) = await OAuthFlow.AuthorizeAsync(otherBrowser, _tokenEndpoint, connectionId, MobileAndDesktop);
        removingRedirect.Dispose();
        var storedBefore = ConnectionSeed.StoredValues(_directory, Label);
        var connectionBefore = (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetRawText();
        var redemptionsBefore = _tokenEndpoint.Requests.Count(request => request.GrantType == "authorization_code");

        // Act
        (await OAuthFlow.CallbackAsync(browser, OAuthFlow.Query(keepingCode, keeping.State))).Dispose();

        // Assert
        Assert.Equal("completed", (await OAuthFlow.OutcomeAsync(otherBrowser, connectionId, removing.AuthorizationId)).GetProperty("status").GetString());
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, keeping.AuthorizationId);
        Assert.Equal("failed", outcome.GetProperty("status").GetString());
        Assert.Equal("appDetailsRefused", outcome.GetProperty("reason").GetString());
        Assert.Equal(redemptionsBefore, _tokenEndpoint.Requests.Count(request => request.GrantType == "authorization_code"));
        Assert.Equal(storedBefore, ConnectionSeed.StoredValues(_directory, Label));
        Assert.Equal(connectionBefore, (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetRawText());
    }

    private static object MobileAndDesktop => new
    {
        redirectChoice = "localhost",
        providerSettings = new { clientId = ClientId, tenantId = ConnectionSeed.TenantId, shape = "public" },
    };

    private async Task<Guid> ConnectedAsync(Browser browser)
    {
        var connectionId = await OAuthFlow.CreateConnectionAsync(browser, _tokenEndpoint, Label, ClientId);
        using var redirect = (await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId)).Redirect;
        Assert.Equal("connected", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
        return connectionId;
    }

    // As the owner does after he made a new secret at the provider, which then accepts only that one.
    private async Task<HttpStatusCode> ReplaceSecretAsync(Browser browser, Guid connectionId)
    {
        _tokenEndpoint.ExpectSecret(ClientId, ReplacedSecret);
        return await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{connectionId}/secret", new { secret = ReplacedSecret, secretExpiresOn = ReplacedExpiry });
    }

    private string? StoredSecret(CretFlowApplication application) =>
        ConnectionSeed.StoredValues(_directory, Label).ClientSecret is { } stored ? ConnectionSeed.Unprotect(application, CredentialKind.ClientSecret, stored) : null;

    private CretFlowApplication Application() =>
        new CretFlowApplication(_directory).WithSyntheticProfiles().WithTokenEndpoint(_tokenEndpoint).WithTimeProvider(_clock);
}

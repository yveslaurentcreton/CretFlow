using System.Net;
using System.Net.Http.Json;

namespace CretFlow.Api.Tests;

public sealed class SessionTests : IDisposable
{
    private const string NewPassword = "example-password-2";
    private const string SessionCookieName = "CretFlow.Session";

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task GetSession_NoSession_ReturnsUnauthorizedWithoutData()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var client = application.CreateClient();

        // Act
        using var response = await client.GetAsync(new Uri("/api/session", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetSession_SignedIn_ReturnsTheOwnerWithTheDisplayName()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var browser = await Browser.WithOwnerAsync(application);
        await browser.StatusAsync(HttpMethod.Delete, "/api/session");
        await browser.SignInAsync();

        // Act
        var session = await browser.Client.GetFromJsonAsync<SessionBody>(new Uri("/api/session", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new SessionBody(Browser.OwnerUserName, Browser.OwnerDisplayName), session);
    }

    [Fact]
    public async Task DeleteSession_SignedIn_EndsTheSession()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        var status = await browser.StatusAsync(HttpMethod.Delete, "/api/session");

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Equal(HttpStatusCode.Unauthorized, await browser.StatusAsync(HttpMethod.Get, "/api/session"));
    }

    [Fact]
    public async Task DeleteSession_CopiedCookieReplayedAfterSignOut_IsRefused()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var browser = await Browser.WithOwnerAsync(application);
        using var phone = new Browser(application);
        Assert.Equal(HttpStatusCode.NoContent, await phone.SignInAsync());
        var copied = browser.Cookie(SessionCookieName);
        Assert.NotNull(copied);

        // Act
        var signOut = await browser.StatusAsync(HttpMethod.Delete, "/api/session");
        using var thief = new Browser(application);
        thief.Cookies.Add(new Uri("https://localhost/"), new Cookie(SessionCookieName, copied));
        var replayed = await thief.StatusAsync(HttpMethod.Get, "/api/session");

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, signOut);
        Assert.Equal(HttpStatusCode.Unauthorized, replayed);
        Assert.Equal(HttpStatusCode.Unauthorized, await phone.StatusAsync(HttpMethod.Get, "/api/session"));
        Assert.Equal(HttpStatusCode.NoContent, await browser.SignInAsync());
    }

    [Fact]
    public async Task DeleteSession_WithoutAntiforgeryToken_ReturnsBadRequestAndKeepsTheSession()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var browser = await Browser.WithOwnerAsync(application);
        browser.SendsAntiforgeryToken = false;

        // Act
        var status = await browser.StatusAsync(HttpMethod.Delete, "/api/session");

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(HttpStatusCode.OK, await browser.StatusAsync(HttpMethod.Get, "/api/session"));
    }

    [Fact]
    public async Task ChangePassword_InOneBrowser_SignsOutTheOtherBrowserAtItsNextRequest()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var laptop = await Browser.WithOwnerAsync(application);
        using var phone = new Browser(application);
        Assert.Equal(HttpStatusCode.NoContent, await phone.SignInAsync());

        // Act
        var status = await laptop.StatusAsync(HttpMethod.Put, "/api/session/password", new { currentPassword = Browser.OwnerPassword, newPassword = NewPassword });

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Equal(HttpStatusCode.OK, await laptop.StatusAsync(HttpMethod.Get, "/api/session"));
        Assert.Equal(HttpStatusCode.Unauthorized, await phone.StatusAsync(HttpMethod.Get, "/api/session"));
        Assert.Equal(HttpStatusCode.Unauthorized, await phone.SignInAsync());
        Assert.Equal(HttpStatusCode.NoContent, await phone.SignInAsync(password: NewPassword));
    }

    [Fact]
    public async Task ChangePassword_WrongCurrentPassword_NamesTheFieldAndKeepsThePassword()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Put, "/api/session/password", new { currentPassword = "not-the-example-password", newPassword = NewPassword });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationBody>(TestContext.Current.CancellationToken);
        Assert.Equal(["currentPassword"], problem?.Errors.Keys);
        using var other = new Browser(application);
        Assert.Equal(HttpStatusCode.NoContent, await other.SignInAsync());
    }

    [Fact]
    public async Task ChangePassword_NewPasswordTooShort_NamesTheField()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Put, "/api/session/password", new { currentPassword = Browser.OwnerPassword, newPassword = "too-short" });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationBody>(TestContext.Current.CancellationToken);
        Assert.Equal(["newPassword"], problem?.Errors.Keys);
    }

    [Fact]
    public async Task ChangePassword_WithoutAntiforgeryToken_ReturnsBadRequestAndKeepsThePassword()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var browser = await Browser.WithOwnerAsync(application);
        browser.SendsAntiforgeryToken = false;

        // Act
        var status = await browser.StatusAsync(HttpMethod.Put, "/api/session/password", new { currentPassword = Browser.OwnerPassword, newPassword = NewPassword });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        using var other = new Browser(application);
        Assert.Equal(HttpStatusCode.NoContent, await other.SignInAsync());
    }

    private sealed record SessionBody(string UserName, string DisplayName);

    private sealed record ValidationBody(Dictionary<string, string[]> Errors);
}

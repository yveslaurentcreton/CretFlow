using System.Net;
using System.Net.Http.Json;
using System.Text;

namespace CretFlow.Api.Tests;

public sealed class SetupTests : IDisposable
{
    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task GetSetup_NoOwner_ReturnsNoContent()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var browser = new Browser(application);

        // Act
        var status = await browser.StatusAsync(HttpMethod.Get, "/api/setup");

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.NotNull(browser.Cookie("XSRF-TOKEN"));
    }

    [Fact]
    public async Task PostSetup_ValidOwner_CreatesTheOwnerAndSignsIn()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var browser = new Browser(application);

        // Act
        var status = await browser.SetUpOwnerAsync();

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
        var session = await browser.Client.GetFromJsonAsync<SessionBody>(new Uri("/api/session", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(new SessionBody(Browser.OwnerUserName, Browser.OwnerDisplayName), session);
        Assert.Equal(HttpStatusCode.NotFound, await browser.StatusAsync(HttpMethod.Get, "/api/setup"));
    }

    [Fact]
    public async Task PostSetup_OwnerExists_ReturnsNotFoundAndCreatesNoAccount()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var owner = await Browser.WithOwnerAsync(application);
        using var stranger = new Browser(application);
        await stranger.StatusAsync(HttpMethod.Get, "/api/session");

        // Act
        var status = await stranger.StatusAsync(HttpMethod.Post, "/api/setup", new { displayName = "Robin Sample", userName = "robin@example.com", password = "another-example-password" });

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal(1L, OwnerCount());
        Assert.Equal(HttpStatusCode.Unauthorized, await stranger.SignInAsync("robin@example.com", "another-example-password"));
    }

    [Fact]
    public async Task PostSetup_PasswordShorterThanTwelve_ReturnsTheRuleAndCreatesNoAccount()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var browser = new Browser(application);
        await browser.StatusAsync(HttpMethod.Get, "/api/setup");

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, "/api/setup", new { displayName = Browser.OwnerDisplayName, userName = Browser.OwnerUserName, password = "elevenchars" });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationBody>(TestContext.Current.CancellationToken);
        Assert.Equal(["password"], problem?.Errors.Keys);
        Assert.Equal(0L, OwnerCount());
        Assert.Equal(HttpStatusCode.NoContent, await browser.StatusAsync(HttpMethod.Get, "/api/setup"));
    }

    [Fact]
    public async Task PostSetup_TwoRequestsRace_CreatesExactlyOneAccount()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var first = new Browser(application);
        using var second = new Browser(application);
        await first.StatusAsync(HttpMethod.Get, "/api/setup");
        await second.StatusAsync(HttpMethod.Get, "/api/setup");

        // Act
        var statuses = await Task.WhenAll(
            first.StatusAsync(HttpMethod.Post, "/api/setup", new { displayName = "Alex Example", userName = "alex@example.com", password = "example-password-1" }),
            second.StatusAsync(HttpMethod.Post, "/api/setup", new { displayName = "Robin Sample", userName = "robin@example.com", password = "example-password-2" }));

        // Assert
        Assert.Equal(1L, OwnerCount());
        Assert.Single(statuses, status => status == HttpStatusCode.NoContent);
        Assert.Single(statuses, status => status is HttpStatusCode.Conflict or HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task PostSetup_WithoutAntiforgeryToken_ReturnsBadRequestAndCreatesNoAccount()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var browser = new Browser(application) { SendsAntiforgeryToken = false };
        await browser.StatusAsync(HttpMethod.Get, "/api/setup");

        // Act
        var status = await browser.StatusAsync(HttpMethod.Post, "/api/setup", new { displayName = Browser.OwnerDisplayName, userName = Browser.OwnerUserName, password = Browser.OwnerPassword });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(0L, OwnerCount());
    }

    [Fact]
    public async Task Database_AfterSetup_HoldsOnlyAHashOfThePassword()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);

        // Act
        using var browser = await Browser.WithOwnerAsync(application);

        // Assert
        var password = Encoding.UTF8.GetBytes(Browser.OwnerPassword);
        foreach (var file in Directory.GetFiles(_directory.DataDirectory, "cretflow.db*"))
        {
            Assert.Equal(-1, ReadWhileOpen(file).AsSpan().IndexOf(password));
        }

        var hash = (string?)SqliteFile.Scalar(_directory.DatabasePath, "SELECT PasswordHash FROM AspNetUsers");
        Assert.NotNull(hash);
        Assert.NotEqual(Browser.OwnerPassword, hash);
        Assert.Equal(1, Convert.FromBase64String(hash)[0]);
    }

    private long OwnerCount() => (long)SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM AspNetUsers")!;

    private sealed record SessionBody(string UserName, string DisplayName);

    private sealed record ValidationBody(Dictionary<string, string[]> Errors);

    // The application keeps these files open, and Windows refuses a read that does not share them.
    private static byte[] ReadWhileOpen(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }
}

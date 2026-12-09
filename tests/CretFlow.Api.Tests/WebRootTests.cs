using System.Net;

namespace CretFlow.Api.Tests;

public sealed class WebRootTests : IDisposable
{
    private const string IndexPage = "<!doctype html><title>CretFlow</title><div id=\"root\"></div>";
    private readonly TestDirectory _directory = new();

    public WebRootTests()
    {
        Directory.CreateDirectory(_directory.WebRootDirectory);
        File.WriteAllText(Path.Combine(_directory.WebRootDirectory, "index.html"), IndexPage);
    }

    public void Dispose() => _directory.Dispose();

    [Theory]
    [InlineData("/")]
    [InlineData("/flows")]
    [InlineData("/flows/00000000-0000-0000-0000-000000000001")]
    [InlineData("/settings/account")]
    public async Task Get_PageRoute_ServesTheIndexPageForTheBrowserToRevalidate(string path)
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var client = application.CreateClient();

        // Act
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoCache);
        Assert.Equal(IndexPage, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("GET", "/api")]
    [InlineData("GET", "/api/unknown")]
    [InlineData("GET", "/api/settings/unknown/deeper")]
    [InlineData("POST", "/api/unknown")]
    [InlineData("DELETE", "/api/flows")]
    public async Task Send_UnknownApiPathSignedIn_ReturnsNotFoundInsteadOfThePage(string method, string path)
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        using var response = await browser.SendAsync(new HttpMethod(method), path);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("<!doctype html>", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("GET", "/api/unknown")]
    [InlineData("POST", "/api/flows")]
    public async Task Send_UnknownApiPathWithoutSession_ReturnsUnauthorized(string method, string path)
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var client = application.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(path, UriKind.Relative));

        // Act
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Get_MissingAssetFile_ReturnsNotFound()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var client = application.CreateClient();

        // Act
        using var response = await client.GetAsync(new Uri("/assets/missing-0000.js", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetHealthz_WithTheFallback_StillAnswersHealth()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var client = application.CreateClient();

        // Act
        using var response = await client.GetAsync(new Uri("/healthz", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
}

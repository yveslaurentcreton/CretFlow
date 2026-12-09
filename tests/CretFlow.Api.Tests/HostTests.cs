using System.Net;

namespace CretFlow.Api.Tests;

public sealed class HostTests : IDisposable
{
    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task GetAsync_UnknownPath_ReturnsNotFound()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var client = application.CreateClient();

        // Act
        using var response = await client.GetAsync(new Uri("/unknown", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}

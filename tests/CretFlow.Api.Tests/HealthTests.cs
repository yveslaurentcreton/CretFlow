using System.Net;

namespace CretFlow.Api.Tests;

public sealed class HealthTests : IDisposable
{
    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task GetHealthz_Running_ReturnsOkWithoutDetails()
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

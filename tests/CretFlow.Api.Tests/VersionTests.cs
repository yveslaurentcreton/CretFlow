using System.Net;
using System.Net.Http.Json;
using System.Reflection;

namespace CretFlow.Api.Tests;

public sealed class VersionTests : IDisposable
{
    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task GetVersion_SignedIn_ReturnsTheBuildVersion()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var browser = await Browser.WithOwnerAsync(application);
        var buildVersion = typeof(HealthCheckCommand).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

        // Act
        using var response = await browser.SendAsync(HttpMethod.Get, "/api/settings/version");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<VersionBody>(TestContext.Current.CancellationToken);
        Assert.Equal(new VersionBody(buildVersion), body);
        Assert.DoesNotContain('+', buildVersion);
    }

    private sealed record VersionBody(string Version);
}

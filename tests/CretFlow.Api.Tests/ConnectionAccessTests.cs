using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace CretFlow.Api.Tests;

public sealed class ConnectionAccessTests : IDisposable
{
    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Send_EveryConnectionEndpointWithoutSession_AnswersUnauthorized()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using (var owner = await Browser.WithOwnerAsync(application))
        {
            await ConnectionEndpointsTests.CreateAsync(owner, ConnectionEndpointsTests.MicrosoftWeb("Contoso"));
        }

        using var visitor = new Browser(application);
        var id = Guid.NewGuid();

        // Act
        HttpStatusCode[] statuses =
        [
            await visitor.StatusAsync(HttpMethod.Get, "/api/connections"),
            await visitor.StatusAsync(HttpMethod.Get, $"/api/connections/{id}"),
            await visitor.StatusAsync(HttpMethod.Post, "/api/connections", ConnectionEndpointsTests.MicrosoftWeb("Fabrikam")),
            await visitor.StatusAsync(HttpMethod.Patch, $"/api/connections/{id}", new { label = "Fabrikam" }),
            await visitor.StatusAsync(HttpMethod.Put, $"/api/connections/{id}/secret", new { secret = "synthetic-client-secret-2" }),
            await visitor.StatusAsync(HttpMethod.Delete, $"/api/connections/{id}"),
        ];

        // Assert
        Assert.All(statuses, status => Assert.Equal(HttpStatusCode.Unauthorized, status));
    }

    [Fact]
    public async Task Send_StateChangesWithoutAntiforgeryToken_AreRefusedAndChangeNothing()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(application);
        var id = await ConnectionEndpointsTests.CreateAsync(browser, ConnectionEndpointsTests.MicrosoftWeb("Contoso"));
        var before = ConnectionSeed.StoredValues(_directory, "Contoso");
        browser.SendsAntiforgeryToken = false;

        // Act
        HttpStatusCode[] statuses =
        [
            await browser.StatusAsync(HttpMethod.Post, "/api/connections", ConnectionEndpointsTests.MicrosoftWeb("Fabrikam")),
            await browser.StatusAsync(HttpMethod.Patch, $"/api/connections/{id}", new { label = "Fabrikam" }),
            await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{id}/secret", new { secret = "synthetic-client-secret-2" }),
            await browser.StatusAsync(HttpMethod.Delete, $"/api/connections/{id}"),
        ];

        // Assert
        Assert.All(statuses, status => Assert.Equal(HttpStatusCode.BadRequest, status));
        using var response = await browser.SendAsync(HttpMethod.Get, "/api/connections");
        var connections = (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("connections");
        Assert.Equal("Contoso", Assert.Single(connections.EnumerateArray()).GetProperty("label").GetString());
        Assert.Equal(before, ConnectionSeed.StoredValues(_directory, "Contoso"));
    }
}

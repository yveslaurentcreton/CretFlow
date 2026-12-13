using System.Net;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests.Flows;

// The state-changing calls of the flows screens need the anti-forgery token and read at most
// FlowRoutes.MaximumRequestBodySize bytes of a body, as every call under the flows group does.
public sealed class FlowManagementAccessTests : IDisposable
{
    private const string DefaultsPath = "/api/settings/flow-defaults";

    private readonly TestDirectory _directory = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Send_StateChangesWithoutAntiforgeryToken_AreRefusedAndChangeNothing()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);
        var flowId = await FlowManagementSeed.CreatedAsync(browser, "Contoso mirror", sourceId, targetId);
        var otherSourceId = await FlowSeed.Microsoft365Async(application, "Northwind Traders", Connectors.Microsoft365.Microsoft365Scopes.CalendarsReadBasic);
        var defaults = await FlowManagementSeed.GetAsync(browser, DefaultsPath);
        var changedDefaults = System.Text.Json.Nodes.JsonNode.Parse(defaults.GetRawText())!.AsObject();
        changedDefaults["titleRetentionDays"] = 0;
        browser.SendsAntiforgeryToken = false;

        // Act
        HttpStatusCode[] statuses =
        [
            await browser.StatusAsync(HttpMethod.Post, "/api/flows", new { template = FlowManagementSeed.TemplateKey, name = "Northwind Traders mirror", sourceConnectionId = otherSourceId, targetConnectionId = targetId }),
            await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/enable"),
            await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/disable"),
            await browser.StatusAsync(HttpMethod.Put, DefaultsPath, changedDefaults),
        ];

        // Assert
        Assert.All(statuses, status => Assert.Equal(HttpStatusCode.BadRequest, status));
        browser.SendsAntiforgeryToken = true;
        var flow = Assert.Single(await FlowManagementSeed.FlowsAsync(browser));
        Assert.Equal("disabled", flow.GetProperty("state").GetString());
        Assert.Equal(defaults.GetRawText(), (await FlowManagementSeed.GetAsync(browser, DefaultsPath)).GetRawText());
    }

    [Fact]
    public async Task Send_BodyLargerThanTheLimit_IsRefusedWith413AndChangesNothing()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);
        var defaults = await FlowManagementSeed.GetAsync(browser, DefaultsPath);
        var padding = new string('x', 300 * 1024);
        var largeDefaults = System.Text.Json.Nodes.JsonNode.Parse(defaults.GetRawText())!.AsObject();
        largeDefaults["padding"] = padding;

        // Act
        HttpStatusCode[] statuses =
        [
            await browser.StatusAsync(HttpMethod.Post, "/api/flows", new { template = FlowManagementSeed.TemplateKey, name = "Contoso mirror", sourceConnectionId = sourceId, targetConnectionId = targetId, settings = new { padding } }),
            await browser.StatusAsync(HttpMethod.Put, DefaultsPath, largeDefaults),
        ];

        // Assert
        Assert.All(statuses, status => Assert.Equal(HttpStatusCode.RequestEntityTooLarge, status));
        Assert.Empty(await FlowManagementSeed.FlowsAsync(browser));
        Assert.Equal(defaults.GetRawText(), (await FlowManagementSeed.GetAsync(browser, DefaultsPath)).GetRawText());
    }

    private CretFlowApplication Application() => new CretFlowApplication(_directory).WithSyntheticProfiles().WithTimeProvider(_clock);
}

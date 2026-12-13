using System.Net;
using CretFlow.Connectors.Microsoft365;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests.Flows;

// Enabling and disabling a flow through the API (REQ-017), and the scope check on enabling (REQ-007).
public sealed class FlowStateEndpointsTests : IDisposable
{
    private readonly TestDirectory _directory = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task EnableThenDisable_DisabledFlow_IsActiveThenDisabled()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);
        var flowId = await FlowManagementSeed.CreatedAsync(browser, "Contoso mirror", sourceId, targetId);

        // Act
        var enabled = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/enable");
        var afterEnable = (await FlowManagementSeed.GetAsync(browser, $"/api/flows/{flowId}")).GetProperty("state").GetString();
        var disabled = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/disable");
        var afterDisable = (await FlowManagementSeed.GetAsync(browser, $"/api/flows/{flowId}")).GetProperty("state").GetString();

        // Assert
        Assert.Equal((HttpStatusCode.NoContent, "active"), (enabled, afterEnable));
        Assert.Equal((HttpStatusCode.NoContent, "disabled"), (disabled, afterDisable));
        Assert.Equal("disabled", Assert.Single(await FlowManagementSeed.FlowsAsync(browser)).GetProperty("state").GetString());
    }

    [Theory]
    [InlineData("enable", true)]
    [InlineData("disable", false)]
    public async Task Transition_NotAllowedFromTheFlowsState_AnswersIllegalTransition(string action, bool enableFirst)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);
        var flowId = await FlowManagementSeed.CreatedAsync(browser, "Contoso mirror", sourceId, targetId);
        if (enableFirst)
        {
            Assert.Equal(HttpStatusCode.NoContent, await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/enable"));
        }

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/flows/{flowId}/{action}");

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("illegalTransition", (await FlowManagementSeed.JsonAsync(response)).GetProperty("reason").GetString());
    }

    // REQ-007: a flow whose definition needs a scope its connection lacks stays disabled.
    [Fact]
    public async Task Enable_FlowAtFullDetailOnAConnectionWithOnlyReadBasic_IsRefusedAndStaysDisabled()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);
        var definition = FlowSeed.Definition(sourceId, targetId);
        FlowSeed.NodeSettings(definition, "shape")["detailLevel"] = "full";
        var flowId = await FlowSeed.FlowAsync(application, definition);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/flows/{flowId}/enable");

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await FlowManagementSeed.JsonAsync(response);
        Assert.Equal("reauthorizationRequired", problem.GetProperty("reason").GetString());
        Assert.Equal(sourceId, problem.GetProperty("connectionId").GetGuid());
        Assert.Equal("Calendars.Read", Microsoft365Scopes.ShortName(Assert.Single(problem.GetProperty("scopes").EnumerateArray()).GetString()!));
        Assert.Equal("disabled", (await FlowManagementSeed.GetAsync(browser, $"/api/flows/{flowId}")).GetProperty("state").GetString());
    }

    [Theory]
    [InlineData("enable")]
    [InlineData("disable")]
    public async Task Transition_UnknownFlow_AnswersNotFound(string action)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        var status = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{Guid.NewGuid()}/{action}");

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    private CretFlowApplication Application() => new CretFlowApplication(_directory).WithSyntheticProfiles().WithTimeProvider(_clock);
}

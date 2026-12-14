using System.Net;
using System.Text.Json.Nodes;
using CretFlow.Api.Flows;
using CretFlow.Api.Tests.Flows;

namespace CretFlow.Api.Tests.GoogleMirror;

// S-054, the decision of 2026-12-14, over the whole mirror chain: once a run has put a mirror on the target calendar,
// the flow's target connection is fixed, between two runs and after the owner disabled the flow; a flow whose runs
// wrote nothing can still move to another calendar.
public sealed class MirrorFixedConnectionsTests
{
    [Fact]
    public async Task Save_AnotherTargetAfterARunMirroredAnEvent_IsRefusedBetweenRunsAndAfterDisablingAndTheMirrorStays()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        world.Graph.Add("Contoso planning", MirrorWorld.NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        Assert.Single(world.Visible);
        var otherTarget = await FlowSeed.GoogleAsync(world.World.Application, "Northwind Traders");
        var definition = await DefinitionAsync(browser, world.FlowId);
        definition["nodes"]![2]!["connectionId"] = otherTarget;

        // Act
        using var betweenRuns = await FlowDefinitionEndpointsTests.SaveAsync(browser, world.FlowId, definition, expectedVersion: 1);
        Assert.Equal(HttpStatusCode.NoContent, await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{world.FlowId}/disable"));
        using var afterDisabling = await FlowDefinitionEndpointsTests.SaveAsync(browser, world.FlowId, definition, expectedVersion: 1);

        // Assert
        foreach (var response in new[] { betweenRuns, afterDisabling })
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("connectionsFixed", (await FlowManagementSeed.JsonAsync(response)).GetProperty("reason").GetString());
        }

        var flow = await FlowDefinitionEndpointsTests.GetFlowAsync(browser, world.FlowId);
        Assert.True(flow.GetProperty("connectionsFixed").GetBoolean());
        Assert.Equal(world.TargetId, flow.GetProperty("definition").GetProperty("nodes")[2].GetProperty("connectionId").GetGuid());
        Assert.Single(world.Visible);
    }

    [Fact]
    public async Task Save_AnotherTargetAfterRunsThatMirroredNothing_IsSaved()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        await world.RunExpectingAsync();
        await world.RunExpectingAsync();
        var otherTarget = await FlowSeed.GoogleAsync(world.World.Application, "Northwind Traders");
        var definition = await DefinitionAsync(browser, world.FlowId);
        definition["nodes"]![2]!["connectionId"] = otherTarget;
        Assert.False((await FlowDefinitionEndpointsTests.GetFlowAsync(browser, world.FlowId)).GetProperty("connectionsFixed").GetBoolean());

        // Act
        using var response = await FlowDefinitionEndpointsTests.SaveAsync(browser, world.FlowId, definition, expectedVersion: 1);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(FlowState.Active, (await world.World.FlowAsync(world.FlowId)).State);
    }

    private static async Task<JsonObject> DefinitionAsync(Browser browser, Guid flowId) =>
        JsonNode.Parse((await FlowDefinitionEndpointsTests.GetFlowAsync(browser, flowId)).GetProperty("definition").GetRawText())!.AsObject();
}

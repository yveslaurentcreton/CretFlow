using System.Net;
using System.Text.Json;
using CretFlow.Api.Attention;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using CretFlow.Api.Tests.Runs;

namespace CretFlow.Api.Tests.GoogleMirror;

// Google's daily usage limit (REQ-045, third scenario): 403 quotaExceeded pauses the flow with one attention item, no
// request reaches Google while it is paused, and the owner's resume makes it due at once.
public sealed class MirrorQuotaTests
{
    [Fact]
    public async Task Run_QuotaExceeded_PausesWithOneAttentionItemAndWritesNothingUntilTheOwnerResumes()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        await world.RunExpectingAsync();
        world.Graph.Add("Contoso review", MirrorWorld.NextWeek, TimeSpan.FromHours(1));
        world.Google.FailNext(GoogleFault.QuotaExceeded);
        await world.RunExpectingAsync(RunOutcome.Paused);
        var pausedItems = await OpenItemsAsync(browser);

        // Act
        var whilePaused = await world.GoogleRequestsDuringAsync(async () =>
        {
            Assert.IsType<RunExecution.NotStarted>(await world.RunAsync());
            await world.World.TicksAsync(60);
            await world.World.RunsEndedAsync();
        });
        var resumed = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{world.FlowId}/resume");
        var flow = await world.World.FlowAsync(world.FlowId);
        var dueNow = flow.NextDueAt <= world.World.Clock.GetUtcNow().UtcDateTime;
        var itemsAfterResume = await OpenItemsAsync(browser);
        using var again = await browser.SendAsync(HttpMethod.Post, $"/api/flows/{world.FlowId}/resume");
        await world.RunExpectingAsync();

        // Assert
        var item = Assert.Single(pausedItems);
        Assert.Equal((AttentionKinds.FlowGoogleUsageLimit, world.FlowId), (item.GetProperty("kind").GetString(), item.GetProperty("subject").GetProperty("id").GetGuid()));
        Assert.Equal(("googleQuota", "quotaExceeded"), (item.GetProperty("details").GetProperty("reason").GetString(), item.GetProperty("details").GetProperty("providerCode").GetString()));
        Assert.Equal(AttentionActions.ResumeFlow, item.GetProperty("action").GetProperty("kind").GetString());
        Assert.Empty(whilePaused);
        Assert.Equal(HttpStatusCode.NoContent, resumed);
        Assert.Equal((FlowState.Active, true), (flow.State, dueNow));
        Assert.Empty(itemsAfterResume);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Single(world.Visible);
    }

    private static async Task<List<JsonElement>> OpenItemsAsync(Browser browser) =>
        [.. (await FlowManagementSeed.GetAsync(browser, "/api/attention")).GetProperty("items").EnumerateArray()];
}

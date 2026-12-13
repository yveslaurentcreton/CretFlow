using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CretFlow.Api.Runs;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Tests.Runs;

// "Run now": POST /api/flows/{id}/run starts a run of an active flow at once (REQ-017). The answer 503 without the
// instance lease is the flows group's, which FlowsInstanceNotActiveTests checks for every flow endpoint.
public sealed class RunNowTests : IDisposable
{
    private readonly RunWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task RunNow_ActiveFlow_AnswersAcceptedWithTheStartAndRunsItForThatReason()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, Path(flowId));
        await _world.RunsEndedAsync();

        // Assert
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(_world.Clock.GetUtcNow().UtcDateTime, body.GetProperty("startedAt").GetDateTime().ToUniversalTime());
        var run = Assert.Single(await _world.RunsAsync(flowId));
        Assert.Equal((RunReason.RunNow, RunOutcome.Succeeded), (run.Reason, run.Outcome));
        Assert.Equal("cursor-1", (await _world.FlowAsync(flowId)).CursorJson);
    }

    // REQ-017, third scenario, the API half.
    [Fact]
    public async Task RunNow_RunOfTheFlowInProgress_AnswersRunInProgressAndStartsNoSecondRun()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await _world.ActiveFlowAsync();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _world.Source.DuringRead = _ => held.Task;
        await _world.TickAsync();
        await Eventually.WaitUntilAsync("the run's read", () => _world.Source.Reads.Count == 1);
        await _world.TicksAsync(60);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, Path(flowId));
        held.SetResult();
        await _world.RunsEndedAsync();

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.Conflict, "runInProgress");
        Assert.Single(_world.Source.Reads);
        Assert.Single(await _world.RunsAsync(flowId));
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("paused")]
    [InlineData("deleting")]
    public async Task RunNow_FlowNotActive_AnswersFlowNotActiveAndStartsNoRun(string state)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await _world.ActiveFlowAsync();
        await _world.ChangeFlowAsync(flowId, flow =>
        {
            switch (state)
            {
                case "disabled":
                    flow.Disable();
                    break;
                case "paused":
                    flow.Pause(Api.Flows.PauseReason.GoogleQuota, _world.Clock.GetUtcNow().UtcDateTime);
                    break;
                default:
                    flow.StartDeleting(Api.Flows.DeletionChoice.Remove);
                    break;
            }
        });

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, Path(flowId));
        await _world.RunsEndedAsync();

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.Conflict, "flowNotActive");
        Assert.Empty(_world.Source.Reads);
    }

    [Fact]
    public async Task RunNow_UnknownFlow_AnswersNotFound()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        var status = await browser.StatusAsync(HttpMethod.Post, Path(Guid.NewGuid()));

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    // The four slots are taken by other flows: the run cannot start now, and the owner is told so.
    [Fact]
    public async Task RunNow_EveryRunSlotTaken_AnswersNoFreeSlotAndStartsNoRun()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        for (var number = 1; number <= RunSlots.Capacity; number++)
        {
            await _world.ActiveFlowAsync($"Fabrikam mirror {number}");
        }

        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _world.Source.DuringRead = _ => held.Task;
        await _world.TickAsync();
        await Eventually.WaitUntilAsync("four runs reading", () => _world.Source.Reads.Count == RunSlots.Capacity);
        var flowId = await _world.ActiveFlowAsync();

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, Path(flowId));
        held.SetResult();
        await _world.RunsEndedAsync();

        // Assert
        await AssertProblemAsync(response, HttpStatusCode.Conflict, "noFreeSlot");
        Assert.Empty(await _world.RunsAsync(flowId));
    }

    private static string Path(Guid flowId) => $"/api/flows/{flowId}/run";

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string reason)
    {
        Assert.Equal(status, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(reason, problem.GetProperty("reason").GetString());
    }
}

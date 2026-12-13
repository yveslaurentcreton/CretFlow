using System.Net;
using CretFlow.Api.Flows;
using CretFlow.Api.Tests.Flows;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Tests.Runs;

// POST /api/flows/{id}/resume (REQ-017): only a flow paused for Google's usage limit or a missing target calendar is
// resumed here, active again and due now; anything else is notPaused.
public sealed class ResumeFlowTests : IDisposable
{
    private readonly RunWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Theory]
    [InlineData(StopReason.TargetCalendarMissing)]
    [InlineData(StopReason.GoogleQuota)]
    public async Task Resume_FlowPausedByTheAction_IsActiveAgainAndDueNow(StopReason reason)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await PausedAsync(reason);

        // Act
        var status = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/resume");

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Active, (PauseReason?)null, (DateTime?)_world.Clock.GetUtcNow().UtcDateTime), (flow.State, flow.PauseReason, flow.NextDueAt));
    }

    [Fact]
    public async Task Resume_ActiveFlow_AnswersNotPaused()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await _world.ActiveFlowAsync();

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/flows/{flowId}/resume");

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await FlowManagementSeed.JsonAsync(response);
        Assert.Equal(("notPaused", "active"), (problem.GetProperty("reason").GetString(), problem.GetProperty("state").GetString()));
    }

    [Fact]
    public async Task Resume_FlowPausedForTheSourcesReauthorization_AnswersNotPausedAndStaysPaused()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await _world.ActiveFlowAsync();
        await _world.ChangeFlowAsync(flowId, flow => flow.Pause(PauseReason.SourceReauthorization, _world.Clock.GetUtcNow().UtcDateTime));

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/flows/{flowId}/resume");

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("notPaused", (await FlowManagementSeed.JsonAsync(response)).GetProperty("reason").GetString());
        Assert.Equal(FlowState.Paused, (await _world.FlowAsync(flowId)).State);
    }

    [Theory]
    [InlineData("resume")]
    [InlineData("retry-items/retry")]
    public async Task Post_UnknownFlow_AnswersNotFound(string action)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        var status = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{Guid.NewGuid()}/{action}");

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    private async Task<Guid> PausedAsync(StopReason reason)
    {
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));
        _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Stop(reason));
        await _world.RunAsync(flowId);
        Assert.Equal(FlowState.Paused, (await _world.FlowAsync(flowId)).State);
        _world.Target.Script = null;
        return flowId;
    }
}

using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Runs;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Flows;

// Disabling and enabling a flow against the run executor (REQ-017, first and second scenarios, the API half), and the
// list's run fields. The use cases the endpoints call run on the synthetic nodes of the run tests.
public sealed class FlowEnableRunTests : IDisposable
{
    private readonly RunWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task Disable_ThenEnable_StartsNoRunWhileDisabledAndContinuesFromTheStoredCursorWithoutRecreatingMirrors()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)), SyntheticSource.Upsert("event-2", "Fabrikam review", RunWorld.At(14, 12)));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)), SyntheticSource.Upsert("event-3", "Northwind Traders call", RunWorld.At(15, 9)));
        Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));
        var writesBefore = _world.Target.Writes;

        // Act
        var disabled = await UseAsync<DisableFlow, FlowStateOutcome>(useCase => useCase.ExecuteAsync(flowId, TestContext.Current.CancellationToken));
        var whileDisabled = await _world.RunAsync(flowId);
        var listedDisabled = Assert.Single(await UseAsync<ListFlows, IReadOnlyList<FlowListItem>>(useCase => useCase.ExecuteAsync(TestContext.Current.CancellationToken)));
        var readsWhileDisabled = _world.Source.Reads.Count;
        var enabled = await UseAsync<EnableFlow, FlowStateOutcome>(useCase => useCase.ExecuteAsync(flowId, TestContext.Current.CancellationToken));
        var afterEnable = await _world.RunAsync(flowId);

        // Assert: disabled, no run and nothing read.
        Assert.IsType<FlowStateOutcome.Changed>(disabled);
        Assert.Equal(new RunExecution.NotStarted(RunNotStartedReason.FlowNotActive), whileDisabled);
        Assert.Equal(1, readsWhileDisabled);
        Assert.Equal(FlowState.Disabled, listedDisabled.Flow.State);
        Assert.Equal(2, listedDisabled.MirroredCount);
        Assert.NotNull(listedDisabled.LastChangeAt);
        Assert.Null(listedDisabled.Progress);

        // Enabled again: the run reads from the stored cursor, writes only the new event and keeps the two mirrors.
        Assert.IsType<FlowStateOutcome.Changed>(enabled);
        Assert.IsType<RunExecution.Finished>(afterEnable);
        Assert.Equal("cursor-1", _world.Source.Reads[^1].CursorJson);
        Assert.Equal(writesBefore + 1, _world.Target.Writes);
        Assert.Equal("event-3", _world.Target.Requests[^1].SourceKey);
        Assert.Null(_world.Target.Requests[^1].Link);
        var links = await _world.LinksAsync(flowId);
        Assert.Equal(["event-1", "event-2", "event-3"], links.Select(link => link.SourceKey));
        Assert.Equal("cursor-2", (await _world.FlowAsync(flowId)).CursorJson);
    }

    // The list reports a run in progress with its progress, and nothing once it ended.
    [Fact]
    public async Task List_RunInProgress_ReportsItsProgress()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));
        FlowListItem? during = null;
        _world.Source.DuringRead = async _ =>
            during = Assert.Single(await UseAsync<ListFlows, IReadOnlyList<FlowListItem>>(useCase => useCase.ExecuteAsync(TestContext.Current.CancellationToken)));

        // Act
        await _world.RunAsync(flowId);
        var after = Assert.Single(await UseAsync<ListFlows, IReadOnlyList<FlowListItem>>(useCase => useCase.ExecuteAsync(TestContext.Current.CancellationToken)));

        // Assert
        Assert.NotNull(during?.Progress);
        Assert.Null(after.Progress);
        Assert.Equal(1, after.MirroredCount);
        Assert.NotNull(after.Flow.LastRunAt);
    }

    private async Task<TResult> UseAsync<TUseCase, TResult>(Func<TUseCase, Task<TResult>> use)
        where TUseCase : notnull
    {
        await using var scope = _world.Application.Services.CreateAsyncScope();
        return await use(scope.ServiceProvider.GetRequiredService<TUseCase>());
    }
}

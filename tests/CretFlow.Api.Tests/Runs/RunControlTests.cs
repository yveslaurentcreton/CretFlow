using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Connectors.Flows;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Runs;

// What ends or holds a run: a stop from a node, the owner disabling the flow meanwhile, the instance lease, the
// stopping application; and what a run shows while it works (REQ-046) and the hooks it passes.
public sealed class RunControlTests : IDisposable
{
    private readonly RunWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task Execute_ActionAnswersStop_PausesTheFlowWithItsReasonLeavesTheCursorAndCountsNoItemAsFailed()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", ThreeItems());
        _world.Target.Script = (_, number) => Task.FromResult<ApplyOutcome?>(number == 2 ? new ApplyOutcome.Stop(StopReason.GoogleQuota) : null);

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.Paused, result.Outcome);
        Assert.Equal(2, _world.Target.Requests.Count);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Paused, (PauseReason?)PauseReason.GoogleQuota, RunWorld.Start.UtcDateTime, (string?)null), (flow.State, flow.PauseReason, flow.PausedAt, flow.CursorJson));
        var run = Assert.Single(await _world.RunsAsync(flowId));
        Assert.Equal((0, 1, "googleQuota"), (run.Counts.Failed, run.Counts.Created, run.Note));
        Assert.Empty(await _world.RetryItemsAsync(flowId));
        Assert.Single(await _world.LinksAsync(flowId));
    }

    [Fact]
    public async Task Execute_TriggerAnswersStop_PausesTheFlowWithItsReasonAndLeavesTheCursor()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Answer(null, new TriggerResult.Stop(StopReason.SourceReauthorization));

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.Paused, result.Outcome);
        Assert.Empty(_world.Target.Requests);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Paused, (PauseReason?)PauseReason.SourceReauthorization, (string?)null), (flow.State, flow.PauseReason, flow.CursorJson));
    }

    [Fact]
    public async Task Execute_ThrottleBudgetSpent_RecordsThrottledAndDoesNotPause()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", ThreeItems());
        _world.Target.Script = (_, number) => Task.FromResult<ApplyOutcome?>(number == 2 ? new ApplyOutcome.Stop(StopReason.ThrottleBudgetSpent) : null);

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.Throttled, result.Outcome);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Active, (PauseReason?)null, (string?)null), (flow.State, flow.PauseReason, flow.CursorJson));
    }

    [Fact]
    public async Task Execute_OwnerDisablesTheFlowThenTheActionAnswersStop_EndsWithoutPausingOrThrowingAndLeavesTheCursor()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", ThreeItems());
        _world.Target.Script = async (_, number) =>
        {
            if (number == 1)
            {
                await _world.ChangeFlowAsync(flowId, flow => flow.Disable());
                return null;
            }

            return new ApplyOutcome.Stop(StopReason.TargetCalendarMissing);
        };

        // Act
        var result = await Record.ExceptionAsync(() => _world.RunAsync(flowId));

        // Assert
        Assert.Null(result);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Disabled, (PauseReason?)null, (DateTime?)null, (string?)null), (flow.State, flow.PauseReason, flow.PausedAt, flow.CursorJson));
        Assert.Equal(RunOutcome.Paused, Assert.Single(await _world.RunsAsync(flowId)).Outcome);
        Assert.Equal(2, _world.Target.Requests.Count);
    }

    [Fact]
    public async Task Execute_OwnerDisablesTheFlowThenTheTriggerAnswersStop_EndsWithoutPausingOrThrowingAndLeavesTheCursor()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Answer(null, new TriggerResult.Stop(StopReason.SourceReauthorization));
        _world.Source.DuringRead = _ => _world.ChangeFlowAsync(flowId, flow => flow.Disable());

        // Act
        var result = await Record.ExceptionAsync(() => _world.RunAsync(flowId));

        // Assert
        Assert.Null(result);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Disabled, (PauseReason?)null, (string?)null), (flow.State, flow.PauseReason, flow.CursorJson));
    }

    // The finish reads the flow fresh; the owner saves it between that read and the finish's save.
    [Fact]
    public async Task Execute_OwnerSavesTheFlowWhileTheRunFinishes_KeepsTheOwnersChangeAndStoresTheCursor()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", ThreeItems());
        var reads = 0;
        _world.AfterFlowRead = async () =>
        {
            // The first read is the run's load, the second the finish's.
            if (++reads == 2)
            {
                await _world.ChangeFlowAsync(flowId, flow => flow.Disable());
            }
        };

        // Act
        var result = await _world.RunAsync(flowId);

        // Assert
        Assert.Equal(RunOutcome.Succeeded, Assert.IsType<RunExecution.Finished>(result).Outcome);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Disabled, "cursor-1"), (flow.State, flow.CursorJson));
        Assert.Equal(RunOutcome.Succeeded, Assert.Single(await _world.RunsAsync(flowId)).Outcome);
    }

    // The owner, and then another writer, save the flow inside both of the finish's attempts: the run ends as interrupted,
    // its items saved and its cursor not, so the next run replays the batch without a write.
    [Fact]
    public async Task Execute_FlowSavedDuringEachAttemptOfTheFinish_EndsInterruptedWithoutThrowingAndLeavesTheCursor()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", ThreeItems());
        var reads = 0;
        var changing = false;
        _world.AfterFlowRead = async () =>
        {
            if (changing || ++reads < 2)
            {
                return;
            }

            // A node moved on the canvas: the flow's row changes, its definition version does not.
            changing = true;
            var moved = RunWorld.Definition();
            moved["nodes"]![0]!["position"]!["x"] = -reads;
            await _world.ChangeFlowAsync(flowId, flow => flow.SaveDefinition(FlowDefinition.FromJson(moved.ToJsonString()), RunWorld.Start.UtcDateTime));
            changing = false;
        };

        // Act
        RunExecution? result = null;
        var exception = await Record.ExceptionAsync(async () => result = await _world.RunAsync(flowId));

        // Assert
        Assert.Null(exception);
        Assert.IsType<RunExecution.Interrupted>(result);
        _world.AfterFlowRead = null;
        Assert.Null((await _world.FlowAsync(flowId)).CursorJson);
        Assert.Equal(3, (await _world.LinksAsync(flowId)).Count);
    }

    [Fact]
    public async Task Execute_ApplicationWithoutTheLease_StartsNoRun()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", ThreeItems());
        using var second = _world.StartApplication(_world.Directory);
        await using var scope = second.Services.CreateAsyncScope();

        // Act
        var result = await scope.ServiceProvider.GetRequiredService<ExecuteRun>().ExecuteAsync(flowId, RunReason.Schedule, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new RunExecution.NotStarted(RunNotStartedReason.NoLease), result);
        Assert.Empty(_world.Source.Reads);
        Assert.Empty(await _world.RunsAsync(flowId));
    }

    [Fact]
    public async Task Execute_LeaseLostDuringAWrite_StopsBeforeTheNextWriteAndLeavesTheCursor()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", ThreeItems());
        _world.Target.Script = async (_, number) =>
        {
            if (number == 2)
            {
                SqliteFile.Execute(_world.Directory.DatabasePath, "UPDATE InstanceLease SET Holder = 'another-instance', ExpiresAtUtc = '2027-01-01 00:00:00'");
                await _world.Application.Services.GetRequiredService<InstanceLeaseHolder>().TakeOrRenewAsync(CancellationToken.None);
            }

            return null;
        };

        // Act
        var result = await _world.RunAsync(flowId);

        // Assert
        Assert.IsType<RunExecution.Interrupted>(result);
        Assert.Equal(2, _world.Target.Requests.Count);
        Assert.Single(await _world.LinksAsync(flowId));
        Assert.Null((await _world.FlowAsync(flowId)).CursorJson);
    }

    // The scheduler passes the application's stopping token (S-021); the run links it with ApplicationStopping.
    [Fact]
    public async Task Execute_StoppingDuringAWrite_SavesThatWritesLinkAndStartsNoOtherItem()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", ThreeItems());
        using var stopping = new CancellationTokenSource();
        _world.Target.Script = async (_, number) =>
        {
            if (number == 2)
            {
                await stopping.CancelAsync();
            }

            return null;
        };

        // Act
        var result = await _world.RunUntilStoppedAsync(flowId, RunReason.Schedule, stopping.Token);

        // Assert
        Assert.IsType<RunExecution.Interrupted>(result);
        Assert.Equal(2, _world.Target.Requests.Count);
        Assert.Equal(["event-1", "event-2"], (await _world.LinksAsync(flowId)).Select(link => link.SourceKey));
        Assert.Equal(2, (await _world.ItemsAsync(result.RunId())).Count);
        Assert.Null((await _world.FlowAsync(flowId)).CursorJson);
    }

    [Fact]
    public async Task Execute_RunOfFourHundredItemsInProgress_ReportsTheItemsAppliedOfTheTotal()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        var items = Enumerable.Range(1, 400).Select(number => (SourceItem)SyntheticSource.Upsert($"event-{number:000}", $"Contoso sync {number}", RunWorld.At(14, 0).AddMinutes(30 * number))).ToArray();
        _world.Source.Batch(null, "cursor-1", items);
        var progress = _world.Application.Services.GetRequiredService<RunProgress>();
        RunProgressSnapshot? during = null;
        _world.Target.Script = (_, number) =>
        {
            if (number == 200)
            {
                during = progress.Find(flowId);
            }

            return Task.FromResult<ApplyOutcome?>(null);
        };

        // Act
        await _world.RunAsync(flowId);

        // Assert
        Assert.Equal(new RunProgressSnapshot(Read: 400, Applied: 199, Total: 400), during);
        Assert.Null(progress.Find(flowId));
    }

    [Fact]
    public async Task Execute_OrdinaryBatch_PassesTheHooksInOrder()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", ThreeItems()[..2]);

        // Act
        await _world.RunAsync(flowId);

        // Assert
        Assert.Equal(
            [RunHook.AfterBatchRead, RunHook.AfterTargetWrite, RunHook.AfterLinkSaved, RunHook.AfterTargetWrite, RunHook.AfterLinkSaved, RunHook.AfterCursorSaved],
            _world.Hooks);
    }

    [Fact]
    public async Task Execute_SnapshotBatch_PassesTheRebaselineHookBeforeEachItem()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Snapshot(null, "cursor-1", SnapshotReason.NoCursor, ThreeItems()[..2]);

        // Act
        await _world.RunAsync(flowId);

        // Assert
        Assert.Equal(
            [
                RunHook.AfterBatchRead,
                RunHook.DuringRebaselineApply, RunHook.AfterTargetWrite, RunHook.AfterLinkSaved,
                RunHook.DuringRebaselineApply, RunHook.AfterTargetWrite, RunHook.AfterLinkSaved,
                RunHook.AfterCursorSaved,
            ],
            _world.Hooks);
    }

    [Fact]
    public async Task ProcessKill_AtTheCursorHook_RestartsOnACopyThatHoldsWhatTheKillLeft()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", ThreeItems());
        var kill = ProcessKill.At(_world, RunHook.AfterCursorSaved);
        await Assert.ThrowsAsync<ProcessKilledException>(() => _world.RunAsync(flowId));
        _world.AtHook = null;

        // Act
        _world.RestartOn(kill.Copy!);
        var result = await _world.RunAsync(flowId);

        // Assert
        Assert.IsType<RunExecution.Finished>(result);
        Assert.Equal(_world.Directory.Root, kill.Copy!.Root);
        Assert.Equal(3, _world.Target.Requests.Count);
        Assert.Equal("cursor-1", _world.Source.Reads[^1].CursorJson);
        Assert.Equal(3, (await _world.LinksAsync(flowId)).Count);
    }

    [Fact]
    public async Task Execute_SecondRunOfAFlowWhileOneIsInProgress_StartsNoRun()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", ThreeItems());
        RunExecution? second = null;
        _world.Target.Script = async (_, number) =>
        {
            if (number == 1)
            {
                await using var scope = _world.Application.Services.CreateAsyncScope();
                second = await scope.ServiceProvider.GetRequiredService<ExecuteRun>().ExecuteAsync(flowId, RunReason.RunNow, CancellationToken.None);
            }

            return null;
        };

        // Act
        var first = await _world.RunAsync(flowId);

        // Assert
        Assert.Equal(new RunExecution.NotStarted(RunNotStartedReason.AlreadyRunning), second);
        Assert.Equal(RunOutcome.Succeeded, Assert.IsType<RunExecution.Finished>(first).Outcome);
        Assert.Single(_world.Source.Reads);
        Assert.Equal(3, _world.Target.Requests.Count);
    }

    [Fact]
    public async Task Execute_FlowNotActive_StartsNoRun()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        await _world.ChangeFlowAsync(flowId, flow => flow.Disable());

        // Act
        var result = await _world.RunAsync(flowId);

        // Assert
        Assert.Equal(new RunExecution.NotStarted(RunNotStartedReason.FlowNotActive), result);
        Assert.Empty(_world.Source.Reads);
    }

    private static SourceItem[] ThreeItems() =>
    [
        SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)),
        SyntheticSource.Upsert("event-2", "Fabrikam review", RunWorld.At(14, 12)),
        SyntheticSource.Upsert("event-3", "Northwind Traders call", RunWorld.At(15, 9)),
    ];
}

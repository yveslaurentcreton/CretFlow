using CretFlow.Api.Attention;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Runs;

// Deleting a flow against its runs (S-050): the check for a run in progress and the delete are one step, a run of a flow
// deleted meanwhile ends as interrupted, and the removal of the mirrors runs from the schedule in a run slot, gets
// stuck on a failure until the owner retries, and survives a kill.
public sealed class FlowDeletionRunTests : IDisposable
{
    private readonly RunWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task Delete_RunOfTheFlowInProgress_AnswersRunInProgressAndChangesNothing()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(1);
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert("event-9", "Fabrikam review", RunWorld.At(15, 10)));
        FlowDeletionOutcome? duringRun = null;
        _world.Target.Script = async (_, _) =>
        {
            duringRun = await DeleteAsync(flowId, DeletionChoice.Keep);
            return null;
        };

        // Act
        var run = await _world.RunAsync(flowId);

        // Assert
        Assert.IsType<FlowDeletionOutcome.RunInProgress>(duringRun);
        Assert.Equal(RunOutcome.Succeeded, Assert.IsType<RunExecution.Finished>(run).Outcome);
        Assert.Equal(FlowState.Active, (await _world.FlowAsync(flowId)).State);
        Assert.Equal(2, (await _world.LinksAsync(flowId)).Count);
    }

    [Fact]
    public async Task Delete_RunThatWouldStartBetweenTheCheckAndTheDelete_DoesNotStart()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(1);
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert("event-9", "Fabrikam review", RunWorld.At(15, 10)));
        var requestsBefore = _world.Target.Requests.Count;
        RunExecution? scheduledMeanwhile = null;
        RunSlotStart? slotMeanwhile = null;
        _world.AfterFlowRead = async () =>
        {
            // The delete has checked and read the flow; a run tries to start before the delete is saved.
            _world.AfterFlowRead = null;
            slotMeanwhile = _world.Slots.TryStart(flowId, RunReason.RunNow);
            scheduledMeanwhile = await _world.RunAsync(flowId);
        };

        // Act
        var outcome = await DeleteAsync(flowId, DeletionChoice.Keep);

        // Assert
        Assert.IsType<FlowDeletionOutcome.Deleted>(outcome);
        Assert.IsType<RunSlotStart.FlowBusy>(slotMeanwhile);
        Assert.Equal(new RunExecution.NotStarted(RunNotStartedReason.AlreadyRunning), scheduledMeanwhile);
        Assert.Equal(requestsBefore, _world.Target.Requests.Count);
        Assert.Single(await _world.RunsAsync(flowId));
        Assert.Empty(await _world.LinksAsync(flowId));
        Assert.False(await _world.ReadAsync(database => database.Flows.AnyAsync(flow => flow.Id == flowId)));
    }

    [Fact]
    public async Task Run_FlowDeletedWhileItsRunWrites_EndsInterruptedWithoutAnExceptionOrAForeignKeyFailure()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", Items(3));
        _world.Target.Script = async (_, number) =>
        {
            if (number == 2)
            {
                await DeleteStoredFlowAsync(flowId);
            }

            return null;
        };

        // Act
        var result = await _world.RunAsync(flowId);

        // Assert
        var interrupted = Assert.IsType<RunExecution.Interrupted>(result);
        var run = Assert.Single(await _world.RunsAsync(flowId));
        Assert.Equal((interrupted.RunId, (RunOutcome?)null), (run.Id, run.Outcome));
        Assert.Equal(2, _world.Target.Requests.Count);
        Assert.Empty(await _world.LinksAsync(flowId));
        Assert.Empty(await _world.RetryItemsAsync(flowId));
    }

    [Fact]
    public async Task Run_FlowDeletedAfterItsLastItemBeforeItsEnd_EndsInterruptedWithoutAnException()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", Items(2));
        var saved = 0;
        _world.AtHook = async (hook, _) =>
        {
            if (hook is RunHook.AfterLinkSaved && ++saved == 2)
            {
                await DeleteStoredFlowAsync(flowId);
            }
        };

        // Act
        var result = await _world.RunAsync(flowId);

        // Assert
        var interrupted = Assert.IsType<RunExecution.Interrupted>(result);
        var run = Assert.Single(await _world.RunsAsync(flowId));
        Assert.Equal((interrupted.RunId, (RunOutcome?)null), (run.Id, run.Outcome));
    }

    [Fact]
    public async Task Schedule_FlowBeingDeletedWithRemove_RemovesItsMirrorsInARunSlotAndDeletesTheFlowWithoutAnOrdinaryRun()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(3);
        var released = new TaskCompletionSource();
        _world.Target.Script = async (request, _) =>
        {
            await released.Task;
            return null;
        };
        var started = Assert.IsType<FlowDeletionOutcome.RemovalStarted>(await DeleteAsync(flowId, DeletionChoice.Remove));
        var removing = await _world.FlowAsync(flowId);

        // Act
        await _world.TicksAsync(1);
        var slotsWhileRemoving = _world.Slots.Running;
        var runNowWhileRemoving = _world.Slots.TryStart(flowId, RunReason.RunNow);
        released.SetResult();
        await _world.RunsEndedAsync();

        // Assert
        Assert.Equal(3, started.Remaining);
        Assert.Equal((FlowState.Deleting, (DeletionChoice?)DeletionChoice.Remove, false), (removing.State, removing.DeletionChoice, removing.IsDeletionStuck));
        Assert.Equal(1, slotsWhileRemoving);
        Assert.IsType<RunSlotStart.FlowBusy>(runNowWhileRemoving);
        var removals = _world.Target.Requests.Skip(3).ToList();
        Assert.Equal(3, removals.Count);
        Assert.All(removals, request => Assert.Null(request.Event));
        Assert.Empty(_world.Target.Events);
        Assert.False(await _world.ReadAsync(database => database.Flows.AnyAsync(flow => flow.Id == flowId)));
        Assert.Empty(await _world.LinksAsync(flowId));
        Assert.Single(await _world.RunsAsync(flowId));
        Assert.Empty(_world.Source.Reads.Skip(1));
    }

    [Fact]
    public async Task Schedule_RemovalThatFails_IsStuckWithOneAttentionItemAndStartsAgainOnlyAfterTheRetry()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(3);
        var failing = true;
        _world.Target.Script = (request, _) =>
            Task.FromResult<ApplyOutcome?>(request.Event is null && failing && request.SourceKey == "event-2" ? new ApplyOutcome.Failed("synthetic.refused") : null);
        await DeleteAsync(flowId, DeletionChoice.Remove);
        await _world.TicksAsync(1);
        await _world.RunsEndedAsync();
        var requestsWhenStuck = _world.Target.Requests.Count;

        // Act
        await _world.TicksAsync(30);
        await _world.RunsEndedAsync();
        var requestsAfterChecks = _world.Target.Requests.Count;
        var stuck = await _world.FlowAsync(flowId);
        var item = Assert.Single(await OpenItemsAsync(flowId));
        failing = false;
        var retried = Assert.IsType<FlowDeletionOutcome.RemovalStarted>(await RetryAsync(flowId));
        var itemsAfterRetry = await OpenItemsAsync(flowId);
        await _world.TicksAsync(1);
        await _world.RunsEndedAsync();

        // Assert
        Assert.Equal(requestsWhenStuck, requestsAfterChecks);
        Assert.Equal((FlowState.Deleting, true), (stuck.State, stuck.IsDeletionStuck));
        Assert.Equal((AttentionKinds.FlowDeletionIncomplete, AttentionSubjectKinds.Flow, flowId), (item.Kind, item.SubjectKind, item.SubjectId));
        Assert.Equal(("synthetic.refused", (int?)2, AttentionActions.RetryDeletion), (item.Details.Reason, item.Details.Count, item.Details.Action));
        Assert.Equal(2, retried.Remaining);
        Assert.Empty(itemsAfterRetry);
        Assert.False(await _world.ReadAsync(database => database.Flows.AnyAsync(flow => flow.Id == flowId)));
        Assert.Empty(await _world.ReadAsync(database => database.AttentionItems.Where(attention => attention.SubjectId == flowId).ToListAsync()));
    }

    [Fact]
    public async Task Remove_RemovalStoppedASecondTime_UpdatesTheOneAttentionItemWithTheMirrorsThatRemain()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(4);
        var stopAt = "event-2";
        _world.Target.Script = (request, _) =>
            Task.FromResult<ApplyOutcome?>(request.Event is null && request.SourceKey == stopAt ? new ApplyOutcome.Stop(StopReason.TargetReauthorization) : null);
        await DeleteAsync(flowId, DeletionChoice.Remove);
        Assert.Equal(DeletionRunEnd.Stuck, await RemoveMirrorsAsync(flowId));
        var first = Assert.Single(await OpenItemsAsync(flowId));

        // Act
        stopAt = "event-3";
        await RetryAsync(flowId);
        var end = await RemoveMirrorsAsync(flowId);

        // Assert
        Assert.Equal(DeletionRunEnd.Stuck, end);
        Assert.Equal(("targetReauthorization", (int?)3), (first.Details.Reason, first.Details.Count));
        var open = Assert.Single(await OpenItemsAsync(flowId));
        Assert.Equal(("targetReauthorization", (int?)2), (open.Details.Reason, open.Details.Count));
        Assert.Single(await _world.ReadAsync(database => database.AttentionItems.Where(attention => attention.SubjectId == flowId && attention.ResolvedAt != null).ToListAsync()));
    }

    [Fact]
    public async Task Remove_ThrottleBudgetSpent_GoesOnByItselfAfterAnIntervalWithoutAnAttentionItem()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(2);
        var throttled = true;
        _world.Target.Script = (request, _) =>
            Task.FromResult<ApplyOutcome?>(request.Event is null && throttled ? new ApplyOutcome.Stop(StopReason.ThrottleBudgetSpent) : null);
        await DeleteAsync(flowId, DeletionChoice.Remove);

        // Act
        var end = await RemoveMirrorsAsync(flowId);
        var endedAt = _world.Clock.GetUtcNow().UtcDateTime;
        var waiting = await _world.FlowAsync(flowId);
        throttled = false;
        await _world.TicksAsync(1);
        await _world.RunsEndedAsync();
        var stillWaiting = await _world.ReadAsync(database => database.Flows.AnyAsync(flow => flow.Id == flowId));
        await _world.TicksAsync(40);
        await _world.RunsEndedAsync();

        // Assert
        Assert.Equal(DeletionRunEnd.Throttled, end);
        Assert.False(waiting.IsDeletionStuck);
        Assert.InRange(waiting.NextDueAt!.Value - endedAt, TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(150));
        Assert.True(stillWaiting);
        Assert.Empty(await OpenItemsAsync(flowId));
        Assert.False(await _world.ReadAsync(database => database.Flows.AnyAsync(flow => flow.Id == flowId)));
    }

    // A kill after Google accepted a removal and before its link was removed: the flow is still Deleting and due, so the
    // next check after the restart goes on, and the removal sent again is done.
    [Fact]
    public async Task Remove_ProcessKilledAfterARemovalBeforeItsLinkWasRemoved_TheNextCheckAfterTheRestartFinishesIt()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(3);
        await DeleteAsync(flowId, DeletionChoice.Remove);
        var kill = ProcessKill.At(_world, RunHook.AfterTargetWrite, occurrence: 2);
        await Assert.ThrowsAsync<ProcessKilledException>(() => RemoveMirrorsAsync(flowId));
        _world.AtHook = null;
        _world.RestartOn(kill.Copy!);
        var afterKill = await _world.FlowAsync(flowId);
        var linksAfterKill = (await _world.LinksAsync(flowId)).Select(link => link.SourceKey).ToList();

        // Act
        await _world.TicksAsync(1);
        await _world.RunsEndedAsync();

        // Assert
        Assert.Equal((FlowState.Deleting, false), (afterKill.State, afterKill.IsDeletionStuck));
        Assert.Equal(2, linksAfterKill.Count);
        Assert.Equal(["event-1", "event-2", "event-2", "event-3"], _world.Target.Requests.Skip(3).Select(request => request.SourceKey).Order());
        Assert.False(await _world.ReadAsync(database => database.Flows.AnyAsync(flow => flow.Id == flowId)));
    }

    [Fact]
    public async Task Keep_RemovalInProgress_AnswersRunInProgressAndKeepsTheRemovalGoing()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(2);
        await DeleteAsync(flowId, DeletionChoice.Remove);
        FlowDeletionOutcome? keep = null;
        FlowDeletionOutcome? retry = null;
        _world.Target.Script = async (request, number) =>
        {
            if (number == 3)
            {
                keep = await KeepRestAsync(flowId);
                retry = await RetryAsync(flowId);
            }

            return null;
        };

        // Act
        var end = await RemoveMirrorsAsync(flowId);

        // Assert
        Assert.IsType<FlowDeletionOutcome.RunInProgress>(keep);
        Assert.IsType<FlowDeletionOutcome.RunInProgress>(retry);
        Assert.Equal(DeletionRunEnd.Deleted, end);
    }

    [Fact]
    public async Task ExecuteRun_FlowBeingDeleted_StartsNoOrdinaryRun()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(1);
        var failing = true;
        _world.Target.Script = (request, _) => Task.FromResult<ApplyOutcome?>(failing ? new ApplyOutcome.Failed("synthetic.refused") : null);
        await DeleteAsync(flowId, DeletionChoice.Remove);
        await RemoveMirrorsAsync(flowId);

        // Act
        var run = await _world.RunAsync(flowId);
        await _world.TicksAsync(3);
        await _world.RunsEndedAsync();

        // Assert
        Assert.Equal(new RunExecution.NotStarted(RunNotStartedReason.FlowNotActive), run);
        Assert.Single(await _world.RunsAsync(flowId));
        Assert.Single(_world.Source.Reads);
        Assert.Equal(2, _world.Target.Requests.Count);
    }

    // An active flow whose source has the given number of events, run once, so that it holds as many mirrors.
    private async Task<Guid> MirroredFlowAsync(int count)
    {
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", Items(count));
        Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));
        Assert.Equal(count, (await _world.LinksAsync(flowId)).Count);
        return flowId;
    }

    private static SourceItem[] Items(int count) =>
        [.. Enumerable.Range(1, count).Select(number => SyntheticSource.Upsert($"event-{number}", $"Contoso sync {number}", RunWorld.At(14, 8 + number)))];

    private async Task<FlowDeletionOutcome> DeleteAsync(Guid flowId, DeletionChoice choice)
    {
        await using var scope = _world.Application.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DeleteFlow>().ExecuteAsync(flowId, choice, TestContext.Current.CancellationToken);
    }

    private async Task<FlowDeletionOutcome> RetryAsync(Guid flowId)
    {
        await using var scope = _world.Application.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DeleteFlow>().RetryAsync(flowId, TestContext.Current.CancellationToken);
    }

    private async Task<FlowDeletionOutcome> KeepRestAsync(Guid flowId)
    {
        await using var scope = _world.Application.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DeleteFlow>().KeepRemainingAsync(flowId, TestContext.Current.CancellationToken);
    }

    private async Task<DeletionRunEnd> RemoveMirrorsAsync(Guid flowId)
    {
        await using var scope = _world.Application.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DeletionRun>().ExecuteAsync(flowId, TestContext.Current.CancellationToken);
    }

    private Task<List<AttentionItem>> OpenItemsAsync(Guid flowId) =>
        _world.ReadAsync(database => database.AttentionItems.AsNoTracking().Where(item => item.SubjectId == flowId && item.ResolvedAt == null).ToListAsync());

    // The flow's row goes as a deletion takes it, behind the run's back: its links and retry items cascade.
    private async Task DeleteStoredFlowAsync(Guid flowId)
    {
        await using var scope = _world.Application.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CretFlowDbContext>().Flows.Where(flow => flow.Id == flowId).ExecuteDeleteAsync();
    }
}

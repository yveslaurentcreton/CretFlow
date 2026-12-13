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

    // Only a flow that is gone turns a failed save into an interrupted run: for a flow that still exists the failure is
    // not explained by a deletion and goes on to the caller, as before.
    [Fact]
    public async Task Run_SaveFailsWhileTheFlowStillExists_ThrowsAsBefore()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", Items(2));
        _world.AtHook = (hook, _) => hook is RunHook.AfterLinkSaved ? throw new DbUpdateException("A synthetic failure of a save.") : Task.CompletedTask;

        // Act
        var thrown = await Record.ExceptionAsync(() => _world.RunAsync(flowId));

        // Assert
        Assert.IsType<DbUpdateException>(thrown);
        Assert.Equal(FlowState.Active, (await _world.FlowAsync(flowId)).State);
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
        Assert.Equal([AttentionActions.RetryDeletion, AttentionActions.KeepRemaining], item.Details.Actions);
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

    // A kill at every point of a removal of three mirrors: after each removal Google accepted and after each link was
    // removed, the last one included, which leaves a flow in Deleting with no link. Each time the flow is left Deleting
    // and due, never stuck and never gone with mirrors left, and the next check after the restart finishes the removal
    // without an ordinary run and without a request for anything but the flow's own mirrors.
    [Theory]
    [InlineData(nameof(RunHook.AfterTargetWrite), 1)]
    [InlineData(nameof(RunHook.AfterTargetWrite), 2)]
    [InlineData(nameof(RunHook.AfterTargetWrite), 3)]
    [InlineData(nameof(RunHook.AfterLinkSaved), 1)]
    [InlineData(nameof(RunHook.AfterLinkSaved), 2)]
    [InlineData(nameof(RunHook.AfterLinkSaved), 3)]
    public async Task Remove_ProcessKilledAtEveryPointOfTheRemoval_TheFlowStaysDueAndTheNextCheckAfterTheRestartFinishesIt(string hookName, int occurrence)
    {
        var hook = Enum.Parse<RunHook>(hookName);

        // Arrange
        var flowId = await MirroredFlowAsync(3);
        await DeleteAsync(flowId, DeletionChoice.Remove);
        var kill = ProcessKill.At(_world, hook, occurrence);
        await Assert.ThrowsAsync<ProcessKilledException>(() => RemoveMirrorsAsync(flowId));
        _world.AtHook = null;
        _world.RestartOn(kill.Copy!);
        var afterKill = await _world.FlowAsync(flowId);
        var linksAfterKill = (await _world.LinksAsync(flowId)).Count;

        // Act
        await _world.TicksAsync(1);
        await _world.RunsEndedAsync();

        // Assert
        var removedBeforeTheKill = hook is RunHook.AfterTargetWrite ? occurrence - 1 : occurrence;
        Assert.Equal((FlowState.Deleting, (DeletionChoice?)DeletionChoice.Remove, false), (afterKill.State, afterKill.DeletionChoice, afterKill.IsDeletionStuck));
        Assert.True(afterKill.NextDueAt <= _world.Clock.GetUtcNow().UtcDateTime);
        Assert.Equal(3 - removedBeforeTheKill, linksAfterKill);
        var removals = _world.Target.Requests.Skip(3).ToList();
        Assert.All(removals, request => Assert.Null(request.Event));
        Assert.Equal(3 + (hook is RunHook.AfterTargetWrite ? 1 : 0), removals.Count);
        Assert.Equal(["event-1", "event-2", "event-3"], removals.Select(request => request.SourceKey).Distinct().Order());
        Assert.False(await _world.ReadAsync(database => database.Flows.AnyAsync(flow => flow.Id == flowId)));
        Assert.Single(await _world.RunsAsync(flowId));
        Assert.Empty(await OpenItemsAsync(flowId));
    }

    // As a run does: a removal Google accepted after this instance lost the lease is not saved here, and nothing more is
    // sent; the instance that holds the lease now finds the flow still Deleting and due.
    [Fact]
    public async Task Remove_LeaseLostDuringARemoval_SendsNoMoreAndSavesNothingAfterIt()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(3);
        await DeleteAsync(flowId, DeletionChoice.Remove);
        _world.Target.Script = async (request, number) =>
        {
            if (number == 5)
            {
                SqliteFile.Execute(_world.Directory.DatabasePath, "UPDATE InstanceLease SET Holder = 'another-instance', ExpiresAtUtc = '2027-01-01 00:00:00'");
                await _world.Application.Services.GetRequiredService<InstanceLeaseHolder>().TakeOrRenewAsync(CancellationToken.None);
            }

            return null;
        };

        // Act
        var end = await RemoveMirrorsAsync(flowId);

        // Assert
        Assert.Equal(DeletionRunEnd.Interrupted, end);
        Assert.Equal(5, _world.Target.Requests.Count);
        Assert.Equal(["event-2", "event-3"], (await _world.LinksAsync(flowId)).Select(link => link.SourceKey).Order());
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Deleting, false), (flow.State, flow.IsDeletionStuck));
    }

    // The application stops during a removal: that removal, which Google accepted, is saved, nothing more is sent, and
    // the flow stays Deleting and due for the next start.
    [Fact]
    public async Task Remove_StoppingDuringARemoval_SavesItAndSendsNoMore()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(3);
        await DeleteAsync(flowId, DeletionChoice.Remove);
        using var stopping = new CancellationTokenSource();
        _world.Target.Script = (_, number) =>
        {
            if (number == 5)
            {
                stopping.Cancel();
            }

            return Task.FromResult<ApplyOutcome?>(null);
        };

        // Act
        DeletionRunEnd end;
        await using (var scope = _world.Application.Services.CreateAsyncScope())
        {
            end = await scope.ServiceProvider.GetRequiredService<DeletionRun>().ExecuteAsync(flowId, stopping.Token);
        }

        // Assert
        Assert.Equal(DeletionRunEnd.Interrupted, end);
        Assert.Equal(5, _world.Target.Requests.Count);
        Assert.Equal(["event-3"], (await _world.LinksAsync(flowId)).Select(link => link.SourceKey));
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Deleting, false), (flow.State, flow.IsDeletionStuck));
    }

    // A removal that throws, as a run that throws: the schedule holds the flow back for an interval rather than starting
    // it again at every check, and then goes on with it.
    [Fact]
    public async Task Schedule_RemovalThatThrows_IsHeldBackForAnIntervalAndThenGoesOn()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(2);
        await DeleteAsync(flowId, DeletionChoice.Remove);
        var thrown = false;
        _world.AtHook = (hook, _) =>
        {
            if (hook is RunHook.AfterLinkSaved && !thrown)
            {
                thrown = true;
                throw new DbUpdateException("A synthetic failure of a save.");
            }

            return Task.CompletedTask;
        };
        await _world.TicksAsync(1);
        await _world.RunsEndedAsync();
        var requestsAfterTheThrow = _world.Target.Requests.Count;

        // Act
        await _world.TicksAsync(3);
        await _world.RunsEndedAsync();
        var requestsSoonAfter = _world.Target.Requests.Count;
        await _world.TicksAsync(40);
        await _world.RunsEndedAsync();

        // Assert
        Assert.True(thrown);
        Assert.Equal(requestsAfterTheThrow, requestsSoonAfter);
        Assert.False(await _world.ReadAsync(database => database.Flows.AnyAsync(flow => flow.Id == flowId)));
    }

    // S-050 with S-052: the removal claims the flow without a run, so the activity shows none of the flow's runs as
    // running while it goes on (an interrupted one stays interrupted), and once the flow is gone its runs are still
    // listed with its name, as they ended.
    [Fact]
    public async Task Activity_FlowBeingDeletedAndGone_ShowsNoRunAsRunningAndKeepsTheRunsAsTheyEnded()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(2);
        await using (var scope = _world.Application.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<CretFlowDbContext>().Runs.Add(Run.Start(Guid.NewGuid(), flowId, "Contoso mirror", 1, RunReason.Schedule, _world.Clock.GetUtcNow().UtcDateTime));
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await DeleteAsync(flowId, DeletionChoice.Remove);
        List<string>? during = null;
        _world.Target.Script = async (request, number) =>
        {
            if (number == 4)
            {
                during = await OutcomesAsync(flowId);
            }

            return null;
        };

        // Act
        Assert.Equal(DeletionRunEnd.Deleted, await RemoveMirrorsAsync(flowId));
        var after = await OutcomesAsync(flowId);

        // Assert
        Assert.Equal(["interrupted", "succeeded"], during);
        Assert.Equal(["interrupted", "succeeded"], after);
    }

    // S-050 with S-025: "remove" on a flow paused for removals the guard held removes every mirror, the held ones too
    // (the owner chose to remove every event of the flow, with their number in the dialog, so the guard is not asked
    // again), and leaves no held mark and no attention item.
    [Fact]
    public async Task Remove_FlowPausedForHeldRemovals_RemovesEveryMirrorAndLeavesNothingHeld()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(3);
        await _world.ChangeFlowAsync(flowId, flow => flow.Pause(PauseReason.RemovalsHeld, _world.Clock.GetUtcNow().UtcDateTime));
        await using (var scope = _world.Application.Services.CreateAsyncScope())
        {
            var now = _world.Clock.GetUtcNow().UtcDateTime;
            foreach (var link in await scope.ServiceProvider.GetRequiredService<CretFlowDbContext>().Links.Where(link => link.FlowId == flowId).ToListAsync(TestContext.Current.CancellationToken))
            {
                link.Hold(now);
            }

            var details = new AttentionDetails { Reason = RunNotes.RemovalsHeld, Count = 3, Threshold = 20, Action = AttentionActions.RemoveHeld, Actions = [AttentionActions.RemoveHeld, AttentionActions.KeepHeld] };
            await scope.ServiceProvider.GetRequiredService<AttentionItems>().RaiseAsync(AttentionKinds.FlowRemovalsHeld, AttentionSubject.Flow(flowId), details, now, TestContext.Current.CancellationToken);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Act
        Assert.IsType<FlowDeletionOutcome.RemovalStarted>(await DeleteAsync(flowId, DeletionChoice.Remove));
        var end = await RemoveMirrorsAsync(flowId);

        // Assert
        Assert.Equal(DeletionRunEnd.Deleted, end);
        Assert.Equal(["event-1", "event-2", "event-3"], _world.Target.Requests.Skip(3).Select(request => request.SourceKey).Order());
        Assert.Empty(_world.Target.Events);
        Assert.Empty(await _world.LinksAsync(flowId));
        Assert.Empty(await _world.ReadAsync(database => database.AttentionItems.Where(item => item.SubjectId == flowId).ToListAsync()));
    }

    // A stuck removal starts again only by the owner's retry, also when the deletion run is asked to start.
    [Fact]
    public async Task Remove_StuckRemovalStartedDirectly_DoesNotStartAndSendsNothing()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(2);
        var failing = true;
        _world.Target.Script = (request, _) => Task.FromResult<ApplyOutcome?>(failing && request.Event is null ? new ApplyOutcome.Failed("synthetic.refused") : null);
        await DeleteAsync(flowId, DeletionChoice.Remove);
        Assert.Equal(DeletionRunEnd.Stuck, await RemoveMirrorsAsync(flowId));
        failing = false;
        var requests = _world.Target.Requests.Count;

        // Act
        var end = await RemoveMirrorsAsync(flowId);

        // Assert
        Assert.Equal(DeletionRunEnd.NotStarted, end);
        Assert.Equal(requests, _world.Target.Requests.Count);
        Assert.Equal(2, (await _world.LinksAsync(flowId)).Count);
        Assert.Single(await OpenItemsAsync(flowId));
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

    // The outcomes the activity history lists for the flow's runs, newest first, each with the flow's name.
    private async Task<List<string>> OutcomesAsync(Guid flowId)
    {
        await using var scope = _world.Application.Services.CreateAsyncScope();
        var listed = await scope.ServiceProvider.GetRequiredService<ReadActivityHistory>().ListAsync(flowId, outcome: null, before: null, pageSize: 50, TestContext.Current.CancellationToken);
        var runs = listed.Entries.OfType<RunEntry>().ToList();
        Assert.All(runs, run => Assert.Equal("Contoso mirror", run.FlowName));
        return [.. runs.Select(run => run.Outcome)];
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

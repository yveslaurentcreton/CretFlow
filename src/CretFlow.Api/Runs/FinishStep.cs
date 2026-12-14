using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Runs;

// Records the end of the run in one transaction: the new cursor (only when every item is applied or in the retry set),
// the run with its counts per node, and the flow's last run and next due time, with jitter (DueTimes) and from the
// interval of the flow's current definition. A held run keeps the cursor and pauses the flow for its held removals
// (HeldRemovalsRecord). A stop pauses the flow for its reason,
// except a spent throttle budget, and so does a definition that cannot run; a flow that is no longer active (the owner disabled it during the run) is not paused,
// since Flow.Pause allows only an active flow. The flow is read fresh, so a change the owner saved during the run is
// kept; a save that loses to another writer once is tried again on fresh data, and one that loses twice ends the run
// as interrupted.
internal sealed partial class FinishStep(
    IFlowRepository flows,
    IRunRepository runs,
    IUnitOfWork unitOfWork,
    InstanceLeaseHolder lease,
    IRunHooks hooks,
    HeldRemovalsRecord heldRemovals,
    TimeProvider timeProvider,
    ILogger<FinishStep> logger,
    FlowFailureAttention attention) : IRunStep
{
    private const int SaveAttempts = 2;

    private readonly IFlowRepository _flows = flows;
    private readonly IRunRepository _runs = runs;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly IRunHooks _hooks = hooks;
    private readonly HeldRemovalsRecord _heldRemovals = heldRemovals;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<FinishStep> _logger = logger;
    private readonly FlowFailureAttention _attention = attention;

    public bool RunsAfterEnd => true;

    public async Task RunAsync(RunState run, CancellationToken cancellationToken)
    {
        if (!_lease.IsHeld)
        {
            run.Interrupt();
            return;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var duration = _timeProvider.GetElapsedTime(run.StartTimestamp);
        var outcome = Outcome(run);
        var movesCursor = outcome is RunOutcome.Succeeded or RunOutcome.FailedItems;
        var reason = run.Run.Reason;
        var note = run.EndNote ?? run.Run.Note;
        for (var attempt = 1; ; attempt++)
        {
            _unitOfWork.DiscardChanges();
            if (await _flows.FindAsync(run.FlowId, CancellationToken.None) is { } flow)
            {
                if (movesCursor)
                {
                    var batch = run.Batch!;
                    flow.MoveCursor(batch.NewCursor, batch.IsSnapshot ? now : null, batch.IsSnapshot ? DueTimes.NextRebaseline(now, Random.Shared) : null);
                }

                if (PauseFor(run) is { } pause && flow.State is FlowState.Active)
                {
                    flow.Pause(pause, now);
                    await _attention.PausedAsync(flow.Id, pause, flow.LastSuccessAt, now, CancellationToken.None);
                }

                await _attention.RunEndedAsync(flow.Id, definitionRan: run.Chain is not null, movesCursor, now, CancellationToken.None);

                await _heldRemovals.RecordAsync(run, flow, movesCursor, now);

                // From the definition saved now, which the owner may have changed during the run.
                flow.RecordRun(now, movesCursor, DueTimes.Next(now, DueTimes.IntervalOf(() => flow.Definition), Random.Shared));
            }
            else
            {
                // The flow was deleted during the run (S-050): the run ends as interrupted, as far as it got.
                _unitOfWork.DiscardChanges();
                run.Interrupt();
                return;
            }

            var record = run.RunSaved ? await _runs.FindAsync(run.Run.Id, CancellationToken.None) : null;
            if (record is null)
            {
                record = run.Run;
                _runs.Add(record);
            }

            record.Finish(reason, note, outcome, duration, run.Total);
            foreach (var node in Nodes(run, outcome))
            {
                _runs.AddNode(node);
            }

            try
            {
                await _unitOfWork.SaveChangesAsync(CancellationToken.None);
                break;
            }
            catch (ConcurrentUpdateException) when (attempt < SaveAttempts)
            {
                // The owner, or another writer, saved the flow since it was read: read it again.
            }
            catch (ConcurrentUpdateException)
            {
                // It lost again: the run ends as far as it got, its items saved and its cursor not, so the next run
                // replays the batch without a write.
                _unitOfWork.DiscardChanges();
                run.Interrupt();
                return;
            }
        }

        _unitOfWork.DiscardChanges();
        run.Result = new RunExecution.Finished(run.Run.Id, outcome);
        LogFinished(_logger, run.FlowId, run.Run.Id, outcome, run.Total.Read, run.Total.Created, run.Total.Updated, run.Total.Removed, run.Total.Failed, (long)duration.TotalMilliseconds);
        if (movesCursor)
        {
            await _hooks.AtAsync(RunHook.AfterCursorSaved, run.FlowId, cancellationToken);
        }
    }

    private static RunOutcome Outcome(RunState run) => run.End switch
    {
        RunEnd.Failed => RunOutcome.Failed,
        RunEnd.Held => RunOutcome.Held,
        RunEnd.Stopped when run.StopReason is StopReason.ThrottleBudgetSpent => RunOutcome.Throttled,
        RunEnd.Stopped => RunOutcome.Paused,
        _ when run.Total.Failed > 0 => RunOutcome.FailedItems,
        _ => RunOutcome.Succeeded,
    };

    // A stop's reason, except a spent throttle budget; a definition that cannot run, which would otherwise fail at every
    // interval for ever (S-046).
    private static PauseReason? PauseFor(RunState run) => run.End is RunEnd.Failed && run.EndNote == RunNotes.DefinitionNotRunnable
        ? PauseReason.DefinitionNotRunnable
        : PauseFor(run.StopReason);

    private static PauseReason? PauseFor(StopReason? reason) => reason switch
    {
        StopReason.SourceReauthorization => PauseReason.SourceReauthorization,
        StopReason.TargetReauthorization => PauseReason.TargetReauthorization,
        StopReason.GoogleQuota => PauseReason.GoogleQuota,
        StopReason.TargetCalendarMissing => PauseReason.TargetCalendarMissing,
        _ => null,
    };

    // Each node of the chain with its counts; a node the run did not reach has no outcome.
    private static IEnumerable<RunNode> Nodes(RunState run, RunOutcome outcome)
    {
        if (run.Chain is not { } chain)
        {
            yield break;
        }

        var position = 0;
        foreach (var node in chain.InOrder)
        {
            var tally = run.Tally(node.Id);
            RunOutcome? nodeOutcome = !tally.Reached ? null
                : run.StoppedAt == node.Id ? outcome
                : node == chain.Trigger && run.End is RunEnd.Failed ? RunOutcome.Failed
                : tally.Counts.Failed > 0 ? RunOutcome.FailedItems
                : RunOutcome.Succeeded;
            yield return new RunNode(run.Run.Id, node.Id, position++, tally.Counts, tally.Duration, nodeOutcome);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Run {RunId} of flow {FlowId} ended {Outcome}: {Read} read, {Created} created, {Updated} updated, {Removed} removed, {Failed} failed, in {DurationMilliseconds} ms")]
    private static partial void LogFinished(ILogger logger, Guid flowId, Guid runId, RunOutcome outcome, int read, int created, int updated, int removed, int failed, long durationMilliseconds);
}

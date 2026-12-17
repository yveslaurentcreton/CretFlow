using CretFlow.Api.Attention;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Api.Runs;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Flows;

// Deleting a flow (REQ-018). "Keep" deletes the flow at once and leaves its mirrors on the target as ordinary events
// that CretFlow no longer touches; an active or paused flow is disabled first, as the flow's states require. "Remove"
// moves the flow to Deleting and makes it due now: DeletionRun removes the mirrors and then deletes the flow. A stuck
// removal is retried, or turned into "keep".
//
// The check for a run in progress and the change are one step: the use case claims the flow in RunProgress, under the
// instance lease, before it reads the flow, so no run can start between the check and the delete (ExecuteRun and the
// run slots refuse a flow that is claimed), and a run or the removal of the mirrors that holds the flow makes the delete
// answer runInProgress; a hold that is neither, such as the stop-marker check's, is waited for (FlowRunClaim). A delete
// changes which connections are used, so it runs under ConnectionUseGate, as creating a flow, saving a definition and
// removing a connection do. A save that loses to another writer of the flow is made once more on fresh data.
//
// "Keep" removes the flow's stop marker from Google first (S-039), since nothing would know of it afterwards: a delete
// that Google does not carry out answers markerNotRemoved and changes nothing. A target connection that cannot be used
// cannot have its marker removed either; the flow is deleted, and the owner removes that marker by hand.
internal sealed partial class DeleteFlow(
    IFlowRepository flows,
    FlowDeletion deletion,
    CretFlowDbContext database,
    IUnitOfWork unitOfWork,
    AttentionItems attention,
    ConnectionUseGate gate,
    FlowRunClaim claim,
    StopMarker marker,
    TimeProvider timeProvider,
    ILogger<DeleteFlow> logger)
{
    private readonly IFlowRepository _flows = flows;
    private readonly FlowDeletion _deletion = deletion;
    private readonly CretFlowDbContext _database = database;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly AttentionItems _attention = attention;
    private readonly ConnectionUseGate _gate = gate;
    private readonly FlowRunClaim _claim = claim;
    private readonly StopMarker _marker = marker;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<DeleteFlow> _logger = logger;

    // DELETE /api/flows/{id}: keep or remove the mirrors.
    public Task<FlowDeletionOutcome> ExecuteAsync(Guid id, DeletionChoice choice, CancellationToken cancellationToken) =>
        _gate.RunAsync(() => _claim.RunAsync(id, () => TwiceAsync(() => choice is DeletionChoice.Keep ? KeepAsync(id, onlyDeleting: false, cancellationToken) : RemoveAsync(id, cancellationToken)), cancellationToken), cancellationToken);

    // POST /api/flows/{id}/deletion/keep: a flow in Deleting is deleted, and the mirrors that remain stay.
    public Task<FlowDeletionOutcome> KeepRemainingAsync(Guid id, CancellationToken cancellationToken) =>
        _gate.RunAsync(() => _claim.RunAsync(id, () => TwiceAsync(() => KeepAsync(id, onlyDeleting: true, cancellationToken)), cancellationToken), cancellationToken);

    // POST /api/flows/{id}/deletion/retry: a stuck removal is due now, and its attention item is resolved.
    public Task<FlowDeletionOutcome> RetryAsync(Guid id, CancellationToken cancellationToken) =>
        _claim.RunAsync(id, () => TwiceAsync(async () =>
        {
            var flow = await _flows.FindAsync(id, cancellationToken);
            if (flow is null)
            {
                return new FlowDeletionOutcome.NotFound();
            }

            if (flow is not { State: FlowState.Deleting, DeletionChoice: DeletionChoice.Remove })
            {
                return new FlowDeletionOutcome.NotDeleting(flow.State);
            }

            var now = Now;
            flow.DeletionDue(now);
            await _attention.ResolveAsync(AttentionKinds.FlowDeletionIncomplete, AttentionSubject.Flow(id), now, cancellationToken);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            LogRetried(_logger, id);
            return new FlowDeletionOutcome.RemovalStarted(await RemainingAsync(id, cancellationToken));
        }), cancellationToken);

    private async Task<FlowDeletionOutcome> KeepAsync(Guid id, bool onlyDeleting, CancellationToken cancellationToken)
    {
        var flow = await _flows.FindAsync(id, cancellationToken);
        if (flow is null)
        {
            return new FlowDeletionOutcome.NotFound();
        }

        if (onlyDeleting && flow.State is not FlowState.Deleting)
        {
            return new FlowDeletionOutcome.NotDeleting(flow.State);
        }

        if (flow.State is FlowState.Active or FlowState.Paused)
        {
            flow.Disable();
        }

        var marker = await _marker.RemoveForDeletionAsync(flow, throttle: null, cancellationToken);
        if (marker is MarkerRemoval.Failed or MarkerRemoval.Throttled)
        {
            _unitOfWork.DiscardChanges();
            return new FlowDeletionOutcome.MarkerNotRemoved();
        }

        flow.StartDeleting(DeletionChoice.Keep);
        var kept = await RemainingAsync(id, cancellationToken);
        await _deletion.DeleteAsync(flow, cancellationToken);
        LogDeleted(_logger, id, kept);
        return new FlowDeletionOutcome.Deleted(MarkerLeft: marker is MarkerRemoval.TargetUnusable);
    }

    private async Task<FlowDeletionOutcome> RemoveAsync(Guid id, CancellationToken cancellationToken)
    {
        var flow = await _flows.FindAsync(id, cancellationToken);
        if (flow is null)
        {
            return new FlowDeletionOutcome.NotFound();
        }

        // The flow's items ask for decisions about a flow that goes away: none of their actions is open to a flow being
        // deleted, so they close with the start of the removal (S-054); the removal raises its own item if it stops.
        flow.StartDeleting(DeletionChoice.Remove);
        flow.DeletionDue(Now);
        await _attention.ResolveAllAsync(AttentionSubject.Flow(id), Now, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        var remaining = await RemainingAsync(id, cancellationToken);
        LogRemovalStarted(_logger, id, remaining);
        return new FlowDeletionOutcome.RemovalStarted(remaining);
    }

    // Every mirror the flow's link store holds, active or retired: the flow's own events on the target.
    private Task<int> RemainingAsync(Guid id, CancellationToken cancellationToken) =>
        _database.Links.AsNoTracking().CountAsync(link => link.FlowId == id, cancellationToken);

    private async Task<FlowDeletionOutcome> TwiceAsync(Func<Task<FlowDeletionOutcome>> change)
    {
        try
        {
            return await change();
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
        }

        try
        {
            return await change();
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
            return new FlowDeletionOutcome.Conflict();
        }
    }

    private DateTime Now => _timeProvider.GetUtcNow().UtcDateTime;

    [LoggerMessage(Level = LogLevel.Information, Message = "Flow {FlowId} deleted; its {Kept} mirrors stay on the target")]
    private static partial void LogDeleted(ILogger logger, Guid flowId, int kept);

    [LoggerMessage(Level = LogLevel.Information, Message = "Flow {FlowId} is being deleted; {Remaining} mirrors are to be removed")]
    private static partial void LogRemovalStarted(ILogger logger, Guid flowId, int remaining);

    [LoggerMessage(Level = LogLevel.Information, Message = "The removal of the mirrors of flow {FlowId} is tried again")]
    private static partial void LogRetried(ILogger logger, Guid flowId);
}

// Deletes a flow, read and tracked by the caller, with its links, retry items and earlier versions (the foreign keys
// cascade) and its attention items, in one save. Runs and run items stay until their retention (S-028).
internal sealed class FlowDeletion(CretFlowDbContext database, IUnitOfWork unitOfWork)
{
    private readonly CretFlowDbContext _database = database;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;

    public async Task DeleteAsync(Flow flow, CancellationToken cancellationToken)
    {
        var items = await _database.AttentionItems
            .Where(item => item.SubjectKind == AttentionSubjectKinds.Flow && item.SubjectId == flow.Id)
            .ToListAsync(cancellationToken);
        _database.AttentionItems.RemoveRange(items);
        _database.Flows.Remove(flow);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }
}

// The claim of a flow in RunProgress for a change that must not meet a run of the flow: while it is held, ExecuteRun and
// the run slots start no run of the flow. Only under the instance lease. A run of the flow, or the removal of its
// mirrors, makes the claim fail at once (runInProgress): a deletion never starts while either is under way. A hold that
// is neither, such as the stop-marker check's for a moment every minute or an answer to held removals, is waited for, as
// an answer waits for one (S-055), up to MaximumWait; a hold that lasts longer refuses as a run does (S-056). The claim
// is released however the change ends.
internal sealed partial class FlowRunClaim(RunProgress progress, InstanceLeaseHolder lease, TimeProvider timeProvider, ILogger<FlowRunClaim> logger)
{
    // As long as an answer to held removals waits.
    public static readonly TimeSpan MaximumWait = ResolveHeldRemovals.MaximumWait;

    private readonly RunProgress _progress = progress;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<FlowRunClaim> _logger = logger;

    public async Task<FlowDeletionOutcome> RunAsync(Guid flowId, Func<Task<FlowDeletionOutcome>> work, CancellationToken cancellationToken)
    {
        if (await ClaimAsync(flowId, cancellationToken) is { } refused)
        {
            return refused;
        }

        try
        {
            return await work();
        }
        finally
        {
            _progress.Finish(flowId);
        }
    }

    // Null once the flow is claimed; otherwise why the change is refused, with nothing claimed.
    private async Task<FlowDeletionOutcome?> ClaimAsync(Guid flowId, CancellationToken cancellationToken)
    {
        var waitingSince = _timeProvider.GetTimestamp();
        while (true)
        {
            if (!_lease.IsHeld)
            {
                return new FlowDeletionOutcome.InstanceNotActive();
            }

            if (_progress.TryStart(flowId))
            {
                return null;
            }

            if (_progress.Holder(flowId) is not { } holder)
            {
                // Released between the two looks: claim it now.
                continue;
            }

            if (holder.Writes)
            {
                return new FlowDeletionOutcome.RunInProgress();
            }

            var left = MaximumWait - _timeProvider.GetElapsedTime(waitingSince);
            if (left <= TimeSpan.Zero)
            {
                LogHoldOutlastedTheWait(_logger, flowId);
                return new FlowDeletionOutcome.RunInProgress();
            }

            LogWaiting(_logger, flowId);
            try
            {
                await holder.Released.WaitAsync(left, _timeProvider, cancellationToken);
            }
            catch (TimeoutException)
            {
                LogHoldOutlastedTheWait(_logger, flowId);
                return new FlowDeletionOutcome.RunInProgress();
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "A deletion of flow {FlowId} waits for a hold of the flow that is not a run")]
    private static partial void LogWaiting(ILogger logger, Guid flowId);

    [LoggerMessage(Level = LogLevel.Information, Message = "A deletion of flow {FlowId} is refused: a hold of the flow did not end in time")]
    private static partial void LogHoldOutlastedTheWait(ILogger logger, Guid flowId);
}

internal abstract record FlowDeletionOutcome
{
    private FlowDeletionOutcome()
    {
    }

    // Deleted with its mirrors kept. MarkerLeft: the flow's stop marker stays on the calendar, since the target connection
    // could not be used to remove it; the owner deletes it in Google Calendar.
    public sealed record Deleted(bool MarkerLeft = false) : FlowDeletionOutcome;

    // The flow is Deleting and its removal is due; Remaining mirrors are to be removed.
    public sealed record RemovalStarted(int Remaining) : FlowDeletionOutcome;

    public sealed record NotFound : FlowDeletionOutcome;

    // A run of the flow, or its removal, is in progress: the owner tries again when it ends.
    public sealed record RunInProgress : FlowDeletionOutcome;

    // A retry or "keep the rest" for a flow that is not being deleted.
    public sealed record NotDeleting(FlowState State) : FlowDeletionOutcome;

    public sealed record InstanceNotActive : FlowDeletionOutcome;

    // The flow's stop marker could not be removed from Google just now: nothing changed (S-039).
    public sealed record MarkerNotRemoved : FlowDeletionOutcome;

    // Another writer saved the flow twice while it was changed.
    public sealed record Conflict : FlowDeletionOutcome;
}

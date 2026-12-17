using CretFlow.Api.Attention;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Runs;

// Removes the mirrors of a flow in Deleting with the choice "remove", and then deletes the flow (REQ-018). The run slots
// start it from the schedule, in a slot of its own, only under the instance lease, and while it runs the flow is claimed
// in RunProgress, so no run of the flow and no delete or retry meets it.
//
// Only the flow's link store is used: each link, active or retired, is the flow's own mirror, and the action removes it
// by the link's deterministic id (the Google action refuses a link whose id is not this flow's own for its source key and
// generation), so the owner's events and other flows' mirrors are never touched (REQ-036). Each removal is paced, waits
// against the throttle budget, and is saved alone: the action's Removed (a delete, or a mirror that was already gone)
// deletes the link at once. A kill in the middle therefore leaves the flow in Deleting, due, with the links of the
// mirrors not yet removed; the next check starts it again, and a removal Google accepted whose link was not saved
// answers 404 or 410 the second time, which is done. When no link is left, the flow, its retry items and its attention
// items are deleted in one transaction, under ConnectionUseGate. Runs and run items stay until their retention. The
// flow's stop marker is removed from Google just before (S-039); a marker that cannot be removed makes the removal stuck,
// like a mirror, and a rate limit on it waits within the same throttle budget.
//
// A stop or a failure of the action ends the removal with the flow still Deleting and not due ("stuck"), and raises or
// updates one attention item flow.deletionIncomplete with the number of mirrors that remain; the owner retries or keeps
// the rest. A spent throttle budget is not stuck: the removal goes on after an interval. A lost lease or a stopping
// application ends it as far as it got, still due.
internal sealed partial class DeletionRun(
    CretFlowDbContext database,
    IFlowRepository flows,
    IUnitOfWork unitOfWork,
    NodeTypeCatalogue catalogue,
    IAccessTokenSource tokens,
    ILinkRepository links,
    InstanceLeaseHolder lease,
    RunProgress progress,
    IRunHooks hooks,
    AttentionItems attention,
    FlowDeletion deletion,
    ConnectionUseGate gate,
    StopMarker marker,
    IHostApplicationLifetime lifetime,
    TimeProvider timeProvider,
    ILogger<DeletionRun> logger)
{
    public const string Step = "deletion";

    // The code of a definition that has no action to remove its mirrors with.
    public const string NoAction = "deletion.noAction";

    // The codes of a stop marker that could not be removed: Google did not carry the delete out, or the target connection
    // cannot be used.
    public const string MarkerNotRemoved = "deletion.markerNotRemoved";
    public const string MarkerTargetUnusable = "deletion.markerTargetUnusable";

    private const int SaveAttempts = 2;

    private readonly CretFlowDbContext _database = database;
    private readonly IFlowRepository _flows = flows;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly NodeTypeCatalogue _catalogue = catalogue;
    private readonly IAccessTokenSource _tokens = tokens;
    private readonly ILinkRepository _links = links;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly RunProgress _progress = progress;
    private readonly IRunHooks _hooks = hooks;
    private readonly AttentionItems _attention = attention;
    private readonly FlowDeletion _deletion = deletion;
    private readonly ConnectionUseGate _gate = gate;
    private readonly StopMarker _marker = marker;
    private readonly IHostApplicationLifetime _lifetime = lifetime;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<DeletionRun> _logger = logger;

    public async Task<DeletionRunEnd> ExecuteAsync(Guid flowId, CancellationToken cancellationToken)
    {
        if (!_lease.IsHeld || !_progress.TryStartRemoval(flowId))
        {
            return DeletionRunEnd.NotStarted;
        }

        try
        {
            using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.ApplicationStopping);
            var end = await RemoveMirrorsAsync(flowId, stopping.Token);
            LogEnded(_logger, flowId, end);
            return end;
        }
        finally
        {
            _progress.Finish(flowId);
        }
    }

    private async Task<DeletionRunEnd> RemoveMirrorsAsync(Guid flowId, CancellationToken stopping)
    {
        var flow = await _flows.FindAsync(flowId, CancellationToken.None);
        _unitOfWork.DiscardChanges();
        if (flow is not { State: FlowState.Deleting, DeletionChoice: DeletionChoice.Remove, IsDeletionStuck: false })
        {
            return DeletionRunEnd.NotStarted;
        }

        var action = ActionOf(flow);
        var context = new NodeRunContext(flowId, _tokens, _timeProvider, _links, _progress, stopping);
        _progress.SetTotal(flowId, await RemainingAsync(flowId));
        while (true)
        {
            if (stopping.IsCancellationRequested || !_lease.IsHeld)
            {
                return DeletionRunEnd.Interrupted;
            }

            // In the order of the events' times, so a removal that stops part way has removed the earliest.
            var link = await _database.Links
                .Where(candidate => candidate.FlowId == flowId)
                .OrderBy(candidate => candidate.StartUtc)
                .ThenBy(candidate => candidate.Id)
                .FirstOrDefaultAsync(CancellationToken.None);
            if (link is null)
            {
                return await DeleteFlowAsync(flowId, context);
            }

            if (action is null)
            {
                return await StuckAsync(flowId, NoAction);
            }

            ApplyOutcome outcome;
            try
            {
                // Not cancelled by the stopping application: a removal once sent is awaited, so its link can be removed.
                outcome = await action.Value.Type.ApplyAsync(
                    new ApplyRequest(action.Value.Node.ConnectionId ?? Guid.Empty, action.Value.Node.Settings, flowId, link.SourceKey, Event: null, link.ToEntry()),
                    context,
                    CancellationToken.None);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return DeletionRunEnd.Interrupted;
            }
            catch (Exception exception)
            {
                // The type only: an exception's message may hold content.
                outcome = new ApplyOutcome.Failed(RunValues.Thrown(Step, exception));
            }

            switch (outcome)
            {
                case ApplyOutcome.Removed:
                    await _hooks.AtAsync(RunHook.AfterTargetWrite, flowId, CancellationToken.None);
                    if (!_lease.IsHeld)
                    {
                        return DeletionRunEnd.Interrupted;
                    }

                    _links.Remove(link);
                    await _unitOfWork.SaveChangesAsync(CancellationToken.None);
                    _unitOfWork.DiscardChanges();
                    _progress.AddApplied(flowId);
                    await _hooks.AtAsync(RunHook.AfterLinkSaved, flowId, CancellationToken.None);
                    break;
                case ApplyOutcome.Stop { Reason: StopReason.ThrottleBudgetSpent }:
                    return await LaterAsync(flowId);
                case ApplyOutcome.Stop stop:
                    return await StuckAsync(flowId, RunValues.Name(stop.Reason));
                case ApplyOutcome.Failed failed:
                    return await StuckAsync(flowId, RunValues.Code(failed.ErrorCode));
                default:
                    // A removal that answered a write: not what was asked, so nothing is taken for done.
                    return await StuckAsync(flowId, RunValues.Code($"{Step}.{outcome.GetType().Name}"));
            }
        }
    }

    // Every mirror is removed: the stop marker goes, and then the flow, with what belongs to it, in one transaction. The
    // marker's delete waits for a rate limit within the same throttle budget as the mirrors' (S-056).
    private async Task<DeletionRunEnd> DeleteFlowAsync(Guid flowId, NodeRunContext context)
    {
        var flow = await _flows.FindAsync(flowId, CancellationToken.None);
        _unitOfWork.DiscardChanges();
        if (flow is not null)
        {
            switch (await _marker.RemoveForDeletionAsync(flow, context, CancellationToken.None))
            {
                case MarkerRemoval.Throttled:
                    return await LaterAsync(flowId);
                case MarkerRemoval.Failed:
                    return await StuckAsync(flowId, MarkerNotRemoved);
                case MarkerRemoval.TargetUnusable:
                    return await StuckAsync(flowId, MarkerTargetUnusable);
            }
        }

        return await _gate.RunAsync(
            () => SaveAsync(flowId, async flow =>
            {
                await _deletion.DeleteAsync(flow, CancellationToken.None);
                return DeletionRunEnd.Deleted;
            }),
            CancellationToken.None);
    }

    private Task<DeletionRunEnd> StuckAsync(Guid flowId, string code) =>
        SaveAsync(flowId, async flow =>
        {
            var remaining = await RemainingAsync(flowId);
            flow.DeletionStuck();
            var details = new AttentionDetails { Reason = code, Count = remaining, Action = AttentionActions.RetryDeletion, Actions = [AttentionActions.RetryDeletion, AttentionActions.KeepRemaining] };
            await _attention.RaiseAsync(AttentionKinds.FlowDeletionIncomplete, AttentionSubject.Flow(flowId), details, Now, CancellationToken.None);
            await _unitOfWork.SaveChangesAsync(CancellationToken.None);
            LogStuck(_logger, flowId, code, remaining);
            return DeletionRunEnd.Stuck;
        });

    // Google asked to wait longer than the budget allows: the removal goes on after an interval, by itself.
    private Task<DeletionRunEnd> LaterAsync(Guid flowId) =>
        SaveAsync(flowId, async flow =>
        {
            flow.DeletionDue(DueTimes.Next(Now, DueTimes.DefaultInterval, Random.Shared));
            await _unitOfWork.SaveChangesAsync(CancellationToken.None);
            return DeletionRunEnd.Throttled;
        });

    // Reads the flow fresh and saves the change; a save that loses to another writer is made once more. Only while the
    // lease is held, and only for a flow still being removed.
    private async Task<DeletionRunEnd> SaveAsync(Guid flowId, Func<Flow, Task<DeletionRunEnd>> change)
    {
        for (var attempt = 1; ; attempt++)
        {
            _unitOfWork.DiscardChanges();
            if (!_lease.IsHeld)
            {
                return DeletionRunEnd.Interrupted;
            }

            if (await _flows.FindAsync(flowId, CancellationToken.None) is not { State: FlowState.Deleting, DeletionChoice: DeletionChoice.Remove } flow)
            {
                return DeletionRunEnd.Interrupted;
            }

            try
            {
                var end = await change(flow);
                _unitOfWork.DiscardChanges();
                return end;
            }
            catch (ConcurrentUpdateException) when (attempt < SaveAttempts)
            {
                // Saved by another writer since it was read: read it again.
            }
        }
    }

    private Task<int> RemainingAsync(Guid flowId) => _database.Links.AsNoTracking().CountAsync(link => link.FlowId == flowId, CancellationToken.None);

    // The flow's action and its node; null when the definition has none the catalogue knows.
    private (FlowNode Node, IActionNode Type)? ActionOf(Flow flow)
    {
        try
        {
            foreach (var node in flow.Definition.Nodes)
            {
                if (_catalogue.Find(node.Type) is IActionNode { Kind: NodeKind.Action } type)
                {
                    return (node, type);
                }
            }
        }
        catch (System.Text.Json.JsonException)
        {
        }

        return null;
    }

    private DateTime Now => _timeProvider.GetUtcNow().UtcDateTime;

    [LoggerMessage(Level = LogLevel.Information, Message = "The removal of the mirrors of flow {FlowId} ended {End}")]
    private static partial void LogEnded(ILogger logger, Guid flowId, DeletionRunEnd end);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The removal of the mirrors of flow {FlowId} stopped with {Code}; {Remaining} mirrors remain until the owner retries or keeps them")]
    private static partial void LogStuck(ILogger logger, Guid flowId, string code, int remaining);
}

// How a deletion run ended: it did not start (no lease, the flow is busy, gone, or not due for a removal), the flow is
// deleted, the removal is stuck until the owner acts, it waits for an interval after a spent throttle budget, or it ended
// as far as it got (the lease was lost or the application is stopping) and goes on at the next check.
internal enum DeletionRunEnd
{
    NotStarted,
    Deleted,
    Stuck,
    Throttled,
    Interrupted,
}

using CretFlow.Api.Attention;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Runs;

internal static class HeldRemovalsServiceCollectionExtensions
{
    public static IServiceCollection AddHeldRemovals(this IServiceCollection services)
    {
        services.AddScoped<ReconcileConfirmation>();
        services.AddScoped<HeldRemovalsRecord>();
        services.AddScoped<ResolveHeldRemovals>();
        return services;
    }
}

// What the end of a run records about held removals, in the finish's unit of work. A held run pauses its active flow,
// marks the links whose removal it held (and no others) and raises the one attention item of the flow, or updates it. A
// run that moved its cursor has applied its batch: no link is held any more, the item resolves itself, and a waiver the
// run used is cleared, so the run after it evaluates the guard again.
internal sealed class HeldRemovalsRecord(ILinkRepository links, AttentionItems attention)
{
    private readonly ILinkRepository _links = links;
    private readonly AttentionItems _attention = attention;

    public async Task RecordAsync(RunState run, Flow flow, bool movesCursor, DateTime now)
    {
        var subject = AttentionSubject.Flow(flow.Id);
        if (run.End is RunEnd.Held)
        {
            // A flow the owner disabled during the run stays disabled, and nothing waits for a decision.
            if (flow.State is not FlowState.Active)
            {
                return;
            }

            // A waived run held again: the owner decides anew, on every removal the item now lists.
            flow.Pause(PauseReason.RemovalsHeld, now);
            flow.ClearGuardWaiver();
            var held = run.Guard.HeldLinkIds.ToHashSet();
            foreach (var link in await _links.ListHeldAsync(flow.Id, CancellationToken.None))
            {
                link.ReleaseHold();
            }

            foreach (var link in await _links.ListAsync(flow.Id, held, CancellationToken.None))
            {
                link.Hold(now);
            }

            var details = new AttentionDetails
            {
                Reason = RunNotes.RemovalsHeld,
                Count = run.Guard.Count,
                Threshold = run.Guard.Threshold,
                Action = AttentionActions.RemoveHeld,
                Actions = [AttentionActions.RemoveHeld, AttentionActions.KeepHeld],
            };
            await _attention.RaiseAsync(AttentionKinds.FlowRemovalsHeld, subject, details, now, CancellationToken.None);
            return;
        }

        if (!movesCursor)
        {
            return;
        }

        if (run.Guard.Waived)
        {
            flow.ClearGuardWaiver();
        }

        foreach (var link in await _links.ListHeldAsync(flow.Id, CancellationToken.None))
        {
            link.ReleaseHold();
        }

        await _attention.ResolveAsync(AttentionKinds.FlowRemovalsHeld, subject, now, CancellationToken.None);
    }
}

// "Remove them" and "Keep them" (REQ-028), for a flow paused because the guard held its removals. Remove waives the
// guard for the held removals, which their links' marks name, until a run applied them; keep retires the held links, so their mirrors stay on the target and are no longer changed.
// Either resolves the flow's item. A flow paused for its held removals is resumed and due now; an active one is due now;
// a disabled flow, or one paused for another reason, stays as it is and applies the decision at its next run (S-054: an
// open item of a flow can always be answered, so disabling the flow leaves no item that nothing can answer). A flow
// being deleted has nothing to decide: the removal closed its items. A save that loses to another writer of the flow is
// made once more on fresh data.
internal sealed partial class ResolveHeldRemovals(
    IFlowRepository flows,
    ILinkRepository links,
    AttentionItems attention,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    ILogger<ResolveHeldRemovals> logger)
{
    private readonly IFlowRepository _flows = flows;
    private readonly ILinkRepository _links = links;
    private readonly AttentionItems _attention = attention;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<ResolveHeldRemovals> _logger = logger;

    public async Task<HeldRemovalsOutcome> ExecuteAsync(Guid flowId, HeldRemovalsChoice choice, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await ResolveAsync(flowId, choice, cancellationToken);
            }
            catch (ConcurrentUpdateException) when (attempt < 2)
            {
                _unitOfWork.DiscardChanges();
            }
            catch (ConcurrentUpdateException)
            {
                _unitOfWork.DiscardChanges();
                return HeldRemovalsOutcome.Conflict;
            }
        }
    }

    private async Task<HeldRemovalsOutcome> ResolveAsync(Guid flowId, HeldRemovalsChoice choice, CancellationToken cancellationToken)
    {
        var flow = await _flows.FindAsync(flowId, cancellationToken);
        if (flow is null)
        {
            _unitOfWork.DiscardChanges();
            return HeldRemovalsOutcome.NotFound;
        }

        var pausedForThem = flow is { State: FlowState.Paused, PauseReason: PauseReason.RemovalsHeld };
        var subject = AttentionSubject.Flow(flowId);
        if (flow.State is FlowState.Deleting || (!pausedForThem && !await _attention.IsOpenAsync(AttentionKinds.FlowRemovalsHeld, subject, cancellationToken)))
        {
            _unitOfWork.DiscardChanges();
            return HeldRemovalsOutcome.NothingHeld;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (choice is HeldRemovalsChoice.Remove)
        {
            flow.WaiveGuardForNextRun();
        }
        else
        {
            foreach (var link in await _links.ListHeldAsync(flowId, cancellationToken))
            {
                link.Retire();
            }
        }

        if (pausedForThem)
        {
            flow.Resume();
        }

        if (flow.State is FlowState.Active)
        {
            flow.MakeDue(now);
        }

        await _attention.ResolveAsync(AttentionKinds.FlowRemovalsHeld, subject, now, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        _unitOfWork.DiscardChanges();
        LogResolved(_logger, flowId, choice);
        return HeldRemovalsOutcome.Resolved;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Flow {FlowId} resumed: the owner chose {Choice} for the removals the guard held")]
    private static partial void LogResolved(ILogger logger, Guid flowId, HeldRemovalsChoice choice);
}

internal enum HeldRemovalsChoice
{
    Remove,
    Keep,
}

internal enum HeldRemovalsOutcome
{
    Resolved,
    NotFound,
    NothingHeld,
    Conflict,
}

// POST /api/flows/{id}/held-removals/remove and .../keep, on the flows group (the instance lease's gate answers 503
// without the lease): 204, 404, or 409 with reason nothingHeld (the flow is neither paused for held removals nor has an
// open item for them, or it is being deleted) or flowChanged.
internal static class HeldRemovalsEndpoints
{
    public const string NothingHeld = "nothingHeld";

    public static RouteGroupBuilder MapHeldRemovals(this RouteGroupBuilder flows)
    {
        flows.MapPost("/{id:guid}/held-removals/remove", (Guid id, ResolveHeldRemovals resolve, CancellationToken cancellationToken) => ResolveAsync(id, HeldRemovalsChoice.Remove, resolve, cancellationToken));
        flows.MapPost("/{id:guid}/held-removals/keep", (Guid id, ResolveHeldRemovals resolve, CancellationToken cancellationToken) => ResolveAsync(id, HeldRemovalsChoice.Keep, resolve, cancellationToken));
        return flows;
    }

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> ResolveAsync(Guid id, HeldRemovalsChoice choice, ResolveHeldRemovals resolve, CancellationToken cancellationToken) =>
        await resolve.ExecuteAsync(id, choice, cancellationToken) switch
        {
            HeldRemovalsOutcome.Resolved => TypedResults.NoContent(),
            HeldRemovalsOutcome.NotFound => TypedResults.NotFound(),
            HeldRemovalsOutcome.NothingHeld => TypedResults.Problem(
                title: "The flow is not waiting for a decision on held removals.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["reason"] = NothingHeld }),
            _ => TypedResults.Problem(
                title: "The flow changed while this request ran. Reload it and try again.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["reason"] = "flowChanged" }),
        };
}

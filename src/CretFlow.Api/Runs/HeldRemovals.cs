using System.Globalization;
using System.Text.Json;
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
//
// The answer covers the held removals that were shown, and nothing else (S-055): the request names the held links by
// id, and unless they are exactly the links marked held now, nothing is changed. The marks, not the attention item, are
// what is compared: a run that applies, retires or removes a held link changes the set without touching the item, and
// a run that holds again marks other links under the same item, which may then say the same as before.
//
// An answer does not cross a run. It claims the flow in RunProgress for its read, its comparison and its save, as the
// deletion of a flow does, under the instance lease: no run starts meanwhile, and while a run of the flow is under way
// the answer is refused with runInProgress and changes nothing, to be given again when the run has ended. A run writes
// the links it is applying in saves of its own, without the flow, so a comparison taken during it could not hold until
// the answer's save. The stop-marker check, another answer and a deletion that starts hold a flow for a moment without a
// run: the answer waits for such a hold, up to MaximumWait, and then claims the flow. The claim is released however the
// answer ends. The answer is still saved under the flow's version, also when it changes nothing of the flow (a disabled
// flow whose links are kept), so that marks a run's end writes without this instance's claim, as around a handover of
// the instance lease, make it lose and compare again.
internal sealed partial class ResolveHeldRemovals(
    IFlowRepository flows,
    ILinkRepository links,
    AttentionItems attention,
    IUnitOfWork unitOfWork,
    RunProgress progress,
    InstanceLeaseHolder lease,
    TimeProvider timeProvider,
    ILogger<ResolveHeldRemovals> logger)
{
    private readonly IFlowRepository _flows = flows;
    private readonly ILinkRepository _links = links;
    private readonly AttentionItems _attention = attention;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly RunProgress _progress = progress;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<ResolveHeldRemovals> _logger = logger;

    // How long an answer waits for a hold of its flow that is not a run, such as the stop-marker check's, before it is
    // refused as during a run.
    public static readonly TimeSpan MaximumWait = TimeSpan.FromSeconds(10);

    // shown: the ids of the held links the owner was shown.
    public async Task<HeldRemovalsOutcome> ExecuteAsync(Guid flowId, HeldRemovalsChoice choice, IReadOnlyCollection<Guid> shown, CancellationToken cancellationToken)
    {
        if (await ClaimAsync(flowId, choice, cancellationToken) is { } refused)
        {
            return refused;
        }

        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await ResolveAsync(flowId, choice, shown, cancellationToken);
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
        finally
        {
            _progress.Finish(flowId);
        }
    }

    // Null once the flow is claimed for this answer; otherwise why it is refused, with nothing claimed.
    private async Task<HeldRemovalsOutcome?> ClaimAsync(Guid flowId, HeldRemovalsChoice choice, CancellationToken cancellationToken)
    {
        var waitingSince = _timeProvider.GetTimestamp();
        while (true)
        {
            if (!_lease.IsHeld)
            {
                return HeldRemovalsOutcome.InstanceNotActive;
            }

            if (_progress.TryHold(flowId))
            {
                return null;
            }

            if (_progress.Holder(flowId) is not { } holder)
            {
                // Released between the two looks: claim it now.
                continue;
            }

            var left = MaximumWait - _timeProvider.GetElapsedTime(waitingSince);
            if (holder.RunId is not null || left <= TimeSpan.Zero)
            {
                LogRunInProgress(_logger, flowId, choice);
                return HeldRemovalsOutcome.RunInProgress;
            }

            LogWaiting(_logger, flowId, choice);
            try
            {
                await holder.Released.WaitAsync(left, _timeProvider, cancellationToken);
            }
            catch (TimeoutException)
            {
                LogRunInProgress(_logger, flowId, choice);
                return HeldRemovalsOutcome.RunInProgress;
            }
        }
    }

    private async Task<HeldRemovalsOutcome> ResolveAsync(Guid flowId, HeldRemovalsChoice choice, IReadOnlyCollection<Guid> shown, CancellationToken cancellationToken)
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

        // Only the flow's own held links are read, so an id of anything else, such as another flow's link, is simply
        // not among them.
        var held = await _links.ListHeldAsync(flowId, cancellationToken);
        if (shown.Count != held.Count || !shown.ToHashSet().SetEquals(held.Select(link => link.Id)))
        {
            _unitOfWork.DiscardChanges();
            LogHeldChanged(_logger, flowId, choice, shown.Count, held.Count);
            return HeldRemovalsOutcome.HeldChanged;
        }

        _flows.MarkChanged(flow);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (choice is HeldRemovalsChoice.Remove)
        {
            flow.WaiveGuardForNextRun();
        }
        else
        {
            foreach (var link in held)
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Flow {FlowId}: {Choice} for held removals was refused and changed nothing: the request named {Shown} held links, and {Held} are held now or they are others")]
    private static partial void LogHeldChanged(ILogger logger, Guid flowId, HeldRemovalsChoice choice, int shown, int held);

    [LoggerMessage(Level = LogLevel.Information, Message = "Flow {FlowId}: {Choice} for held removals was refused and changed nothing: a run of the flow is in progress, or a hold of it did not end in time")]
    private static partial void LogRunInProgress(ILogger logger, Guid flowId, HeldRemovalsChoice choice);

    [LoggerMessage(Level = LogLevel.Information, Message = "Flow {FlowId}: {Choice} for held removals waits for a hold of the flow that is not a run")]
    private static partial void LogWaiting(ILogger logger, Guid flowId, HeldRemovalsChoice choice);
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

    // The held links are not the ones the request named: nothing was changed.
    HeldChanged,
    Conflict,

    // A run of the flow is under way (or a hold of it did not end in time): nothing was changed (S-055).
    RunInProgress,

    // This instance does not hold the instance lease.
    InstanceNotActive,
}

// The held links the owner was shown, by id, as the attention list answered them (heldRemovals[].events[].linkId).
internal sealed record HeldRemovalsRequest(IReadOnlyList<Guid>? LinkIds);

// POST /api/flows/{id}/held-removals/remove and .../keep, on the flows group (the instance lease's gate answers 503
// without the lease), with the body { "linkIds": [...] }: 204, 400 without the ids or with more than MaximumLinkIds,
// 404, or 409 with reason nothingHeld (the flow is neither paused for held removals nor has an open item for them, or it
// is being deleted), heldRemovalsChanged (the held links are not exactly the ones named), runInProgress (a run of the
// flow is under way, or a hold of it did not end in time) or flowChanged.
internal static class HeldRemovalsEndpoints
{
    public const string NothingHeld = "nothingHeld";

    public const string HeldChanged = "heldRemovalsChanged";

    // A whole window of a busy calendar can be held at once, which is some thousands of links; no mailbox's window
    // comes near this number.
    public const int MaximumLinkIds = 20_000;

    // That many ids are about 780 KB of JSON, more than the 256 KB of the other requests about flows.
    public const long MaximumRequestBodySize = 1024 * 1024;

    private const string LinkIdsField = "linkIds";

    public static RouteGroupBuilder MapHeldRemovals(this RouteGroupBuilder flows)
    {
        flows.MapPost("/{id:guid}/held-removals/remove", (Guid id, HttpRequest http, ResolveHeldRemovals resolve, CancellationToken cancellationToken) => ResolveAsync(id, HeldRemovalsChoice.Remove, http, resolve, cancellationToken))
            .WithMetadata(new RequestSizeLimit(MaximumRequestBodySize));
        flows.MapPost("/{id:guid}/held-removals/keep", (Guid id, HttpRequest http, ResolveHeldRemovals resolve, CancellationToken cancellationToken) => ResolveAsync(id, HeldRemovalsChoice.Keep, http, resolve, cancellationToken))
            .WithMetadata(new RequestSizeLimit(MaximumRequestBodySize));
        return flows;
    }

    // The body is read here rather than bound, as for the delete: a request without one meets the instance lease's gate
    // first and is then refused with the field it lacks. Anything that is not a list of ids is refused the same way. A
    // body beyond the bound that was sent without its length fails while it is read (RequestBodyLimit); read here, that
    // is answered here, as the binding would.
    private static async Task<Results<NoContent, ValidationProblem, NotFound, ProblemHttpResult>> ResolveAsync(Guid id, HeldRemovalsChoice choice, HttpRequest http, ResolveHeldRemovals resolve, CancellationToken cancellationToken)
    {
        HeldRemovalsRequest? request = null;
        if (http.HasJsonContentType())
        {
            try
            {
                request = await http.ReadFromJsonAsync<HeldRemovalsRequest>(cancellationToken);
            }
            catch (JsonException)
            {
            }
            catch (BadHttpRequestException tooLarge) when (tooLarge.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                return TypedResults.Problem(
                    title: string.Create(CultureInfo.InvariantCulture, $"The request body is larger than {MaximumRequestBodySize} bytes."),
                    statusCode: StatusCodes.Status413PayloadTooLarge);
            }
        }

        if (request?.LinkIds is not { } shown)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { [LinkIdsField] = ["Send the ids of the held links that were shown."] });
        }

        if (shown.Count > MaximumLinkIds)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                [LinkIdsField] = [string.Create(CultureInfo.InvariantCulture, $"At most {MaximumLinkIds} held links can be answered in one request.")],
            });
        }

        return await resolve.ExecuteAsync(id, choice, shown, cancellationToken) switch
        {
            HeldRemovalsOutcome.Resolved => TypedResults.NoContent(),
            HeldRemovalsOutcome.NotFound => TypedResults.NotFound(),
            HeldRemovalsOutcome.NothingHeld => TypedResults.Problem(
                title: "The flow is not waiting for a decision on held removals.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["reason"] = NothingHeld }),
            HeldRemovalsOutcome.HeldChanged => TypedResults.Problem(
                title: "The held removals are no longer the ones that were shown, so nothing was changed. Check them again.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["reason"] = HeldChanged }),
            HeldRemovalsOutcome.RunInProgress => TypedResults.Problem(
                title: "A run of this flow is in progress. Try again when it has ended.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["reason"] = RunNowEndpoint.RunInProgress }),
            HeldRemovalsOutcome.InstanceNotActive => Connections.InstanceLeaseGate.Refusal(),
            _ => TypedResults.Problem(
                title: "The flow changed while this request ran. Reload it and try again.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["reason"] = "flowChanged" }),
        };
    }
}

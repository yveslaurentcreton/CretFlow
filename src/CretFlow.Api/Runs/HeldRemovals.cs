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
        services.AddScoped<IAttentionSubjects, FlowAttentionSubjects>();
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
// Either resumes the flow, resolves its item and makes it due now. A save that loses to another writer of the flow is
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

        if (flow is not { State: FlowState.Paused, PauseReason: PauseReason.RemovalsHeld })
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

        flow.Resume();
        flow.MakeDue(now);
        await _attention.ResolveAsync(AttentionKinds.FlowRemovalsHeld, AttentionSubject.Flow(flowId), now, cancellationToken);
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
// without the lease): 204, 404, or 409 with reason nothingHeld (the flow is not paused for held removals) or
// flowChanged.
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

// Describes the items about flows for the attention list: the flow's name, and for held removals the links that wait,
// grouped by series, each with its start and the title its run items last recorded within the title retention. Only
// ids, times and that title are read; the item itself stores no title.
internal sealed class FlowAttentionSubjects(CretFlowDbContext database, IRunRepository runs, TimeProvider timeProvider) : IAttentionSubjects
{
    private readonly CretFlowDbContext _database = database;
    private readonly IRunRepository _runs = runs;
    private readonly TimeProvider _timeProvider = timeProvider;

    public string SubjectKind => AttentionSubjectKinds.Flow;

    public async Task<IReadOnlyDictionary<Guid, AttentionItemDescription>> DescribeAsync(IReadOnlyList<AttentionItem> items, CancellationToken cancellationToken)
    {
        var flowIds = items.Select(item => item.SubjectId).Distinct().ToList();
        var names = await _database.Flows.AsNoTracking()
            .Where(flow => flowIds.Contains(flow.Id))
            .ToDictionaryAsync(flow => flow.Id, flow => flow.Name, cancellationToken);
        var held = items.Where(item => item.IsOpen && item.Kind == AttentionKinds.FlowRemovalsHeld).Select(item => item.SubjectId).ToList();
        var groups = held.Count == 0 ? [] : await HeldRemovalsAsync(held, cancellationToken);
        return items.ToDictionary(
            item => item.Id,
            item => new AttentionItemDescription(
                names.GetValueOrDefault(item.SubjectId),
                null,
                null,
                null,
                item.IsOpen && item.Kind == AttentionKinds.FlowRemovalsHeld ? groups.GetValueOrDefault(item.SubjectId, []) : null));
    }

    private async Task<Dictionary<Guid, IReadOnlyList<HeldRemovalGroup>>> HeldRemovalsAsync(List<Guid> flowIds, CancellationToken cancellationToken)
    {
        var links = await _database.Links.AsNoTracking()
            .Where(link => flowIds.Contains(link.FlowId) && link.HeldForRemovalAt != null)
            .Select(link => new { link.Id, link.FlowId, link.StartUtc, link.SeriesId })
            .ToListAsync(cancellationToken);
        var titles = await TitlesAsync([.. links.Select(link => link.Id)], cancellationToken);
        return links
            .GroupBy(link => link.FlowId)
            .ToDictionary(
                flow => flow.Key,
                flow => (IReadOnlyList<HeldRemovalGroup>)[.. flow
                    .GroupBy(link => link.SeriesId)
                    .Select(series => new HeldRemovalGroup(series.Key, [.. series
                        .OrderBy(link => link.StartUtc)
                        .Select(link => new HeldRemoval(link.Id, link.StartUtc, titles.GetValueOrDefault(link.Id)))]))
                    .OrderBy(group => group.SeriesId is null)
                    .ThenBy(group => group.Events[0].StartUtc)]);
    }

    // The newest title each link's run items recorded within the title retention; none when the retention is 0.
    private async Task<Dictionary<Guid, string>> TitlesAsync(List<Guid> linkIds, CancellationToken cancellationToken)
    {
        var retentionDays = await _runs.TitleRetentionDaysAsync(cancellationToken);
        if (retentionDays <= 0 || linkIds.Count == 0)
        {
            return [];
        }

        var since = _timeProvider.GetUtcNow().UtcDateTime.AddDays(-retentionDays);
        var recorded = await _database.RunItems.AsNoTracking()
            .Where(item => item.LinkId != null && linkIds.Contains(item.LinkId.Value) && item.Title != null && item.RecordedAt >= since)
            .Select(item => new { LinkId = item.LinkId!.Value, item.RecordedAt, item.Position, Title = item.Title! })
            .ToListAsync(cancellationToken);
        return recorded
            .GroupBy(item => item.LinkId)
            .ToDictionary(link => link.Key, link => link.OrderBy(item => item.RecordedAt).ThenBy(item => item.Position).Last().Title);
    }
}

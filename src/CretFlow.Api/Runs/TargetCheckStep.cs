using CretFlow.Api.Attention;
using CretFlow.Api.Data;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Runs;

// The target side of a re-baseline (REQ-036, REQ-037, REQ-027), after its apply: the flow's events on the target are
// listed in the batch's window, to the last page before anything is changed, and compared with the link store. A
// listing that is not complete changes nothing; a run that the guard held, that failed or that stopped never gets here.
// Per listed event, cancelled is decided before any etag is looked at:
//
// - the stop marker: left alone, and not counted;
// - a linked mirror that is cancelled: recreated under the next generation (note deletedInGoogle);
// - a cancelled event without a link: left alone, since a bare cancelled event cannot be told apart;
// - a linked mirror whose etag differs from the link's: written over with the shaped event of this run's snapshot (note
//   editedInGoogle);
// - an event tagged as a mirror of this flow that no link follows (an orphan): removed (note orphan), unless the orphans
//   and the run's other removals are above the mass-deletion guard's threshold, when every orphan is left: the run notes
//   orphansKept and the flow's one flow.orphansKept item says how many, without an action. A complete list that finds no
//   more than the threshold resolves that item.
//
// An active link inside the window that the list lacks altogether (Google purged its cancelled mirror) is recreated too.
// Only active links whose source event this run shaped into a mirror are corrected; retired links are not followed. The
// etag comparison assumes that Google changes an event's etag only when the event changes (S-029 checks it). Each
// correction is saved with its run item, one transaction each, as the apply does; a failure is recorded without a
// retry item, since the next re-baseline checks again. A spent throttle budget ends the check and not the run.
internal sealed partial class TargetCheckStep(
    ILinkRepository links,
    IRunRepository runs,
    IUnitOfWork unitOfWork,
    InstanceLeaseHolder lease,
    IRunHooks hooks,
    AttentionItems attention,
    TimeProvider timeProvider,
    ILogger<TargetCheckStep> logger) : IRunStep
{
    public const string Step = "check";

    // The list reaches a day beyond the window on either side: Google bounds an all-day event by the calendar's time
    // zone, the link by UTC, and a mirror at the window's border must be listed rather than taken for purged.
    public static readonly TimeSpan ListMargin = TimeSpan.FromDays(1);

    private readonly ILinkRepository _links = links;
    private readonly IRunRepository _runs = runs;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly IRunHooks _hooks = hooks;
    private readonly AttentionItems _attention = attention;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<TargetCheckStep> _logger = logger;
    private bool _recordsContent;

    public async Task RunAsync(RunState run, CancellationToken cancellationToken)
    {
        if (run.Batch is not { IsSnapshot: true } batch)
        {
            return;
        }

        if (run.Stopping.IsCancellationRequested || !_lease.IsHeld)
        {
            run.Interrupt();
            return;
        }

        var chain = run.Chain!;
        var window = batch.Window;
        TargetListing listing;
        try
        {
            listing = await chain.ActionNode.ListTargetAsync(
                new TargetListRequest(chain.Action.ConnectionId, chain.Action.Settings, run.FlowId, window.StartUtc - ListMargin, window.EndUtc + ListMargin),
                run.Context,
                run.Stopping);
        }
        catch (OperationCanceledException) when (run.Stopping.IsCancellationRequested)
        {
            run.Interrupt();
            return;
        }
        catch (Exception exception)
        {
            LogListThrew(_logger, run.FlowId, exception.GetType().Name);
            return;
        }

        switch (listing)
        {
            case TargetListing.Complete complete:
                await CheckAsync(run, complete.Events, cancellationToken);
                return;
            case TargetListing.Failed failed:
                LogListIncomplete(_logger, run.FlowId, failed.ErrorCode);
                return;
            case TargetListing.Stop { Reason: StopReason.ThrottleBudgetSpent }:
                LogThrottled(_logger, run.FlowId);
                return;
            case TargetListing.Stop stop:
                run.Stop(stop.Reason, chain.Action.Id);
                return;
            default:
                return;
        }
    }

    private async Task CheckAsync(RunState run, IReadOnlyList<TargetEvent> listed, CancellationToken cancellationToken)
    {
        var (corrections, kept) = await PlanAsync(run, listed);
        if (!await RecordOrphansKeptAsync(run, kept))
        {
            return;
        }

        if (corrections.Count == 0)
        {
            return;
        }

        _recordsContent = await _runs.TitleRetentionDaysAsync(CancellationToken.None) > 0;
        _unitOfWork.DiscardChanges();
        foreach (var correction in corrections)
        {
            if (run.Stopping.IsCancellationRequested || !_lease.IsHeld)
            {
                run.Interrupt();
                return;
            }

            if (!await CorrectAsync(run, correction, cancellationToken))
            {
                return;
            }
        }
    }

    // The orphans the guard kept on the run and in the flow's item, or the item resolved: in its own save, before the
    // first correction. False when the run lost its lease.
    private async Task<bool> RecordOrphansKeptAsync(RunState run, OrphansKept? kept)
    {
        if (!_lease.IsHeld)
        {
            run.Interrupt();
            return false;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var subject = AttentionSubject.Flow(run.FlowId);
        _unitOfWork.DiscardChanges();
        if (kept is { } orphans)
        {
            run.Run.Describe(run.Run.Reason, RunNotes.OrphansKept);
            var details = new AttentionDetails { Reason = RunNotes.OrphansKept, Count = orphans.Count, Threshold = orphans.Threshold };
            await _attention.RaiseAsync(AttentionKinds.FlowOrphansKept, subject, details, now, CancellationToken.None);
        }
        else
        {
            await _attention.ResolveAsync(AttentionKinds.FlowOrphansKept, subject, now, CancellationToken.None);
        }

        // Not cancelled, as every save of a run.
        await _unitOfWork.SaveChangesAsync(CancellationToken.None);
        _unitOfWork.DiscardChanges();
        return true;
    }

    // What the check will correct, decided from the whole list before the first write, and the orphans the guard keeps.
    private async Task<(List<Correction> Corrections, OrphansKept? Kept)> PlanAsync(RunState run, IReadOnlyList<TargetEvent> listed)
    {
        var window = run.Batch!.Window;
        var links = await _links.ListForCheckAsync(run.FlowId, CancellationToken.None);
        var linked = new Dictionary<string, CheckedLink>(StringComparer.Ordinal);
        foreach (var link in links)
        {
            linked.TryAdd(link.TargetId, link);
        }

        // The shaped event of each source key this run read: a snapshot holds every source event of the window.
        var mirrors = new Dictionary<string, (MirrorEvent Mirror, string? SeriesId)>(StringComparer.Ordinal);
        foreach (var item in run.Items)
        {
            if (item is { Source: SourceUpsert upsert, Shape: MirrorEvent mirror, FailedAt: null })
            {
                mirrors[upsert.SourceKey] = (mirror, upsert.Event.SeriesId);
            }
        }

        var corrections = new List<Correction>();
        var orphans = new List<Correction>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var target in listed)
        {
            // A page that repeated an event checks it once.
            if (!seen.Add(target.Id) || target.Kind == TargetEventKind.Marker)
            {
                continue;
            }

            if (linked.TryGetValue(target.Id, out var link))
            {
                if (link.State != LinkState.Active || !mirrors.TryGetValue(link.SourceKey, out var shaped))
                {
                    continue;
                }

                // Cancelled first: a cancelled event in a list may carry its id and status only, and its etag is never
                // compared.
                if (target.IsCancelled)
                {
                    corrections.Add(new Correction(TargetCorrection.Recreate, target, link, shaped.Mirror, shaped.SeriesId));
                }
                else if (target.Etag != link.Etag)
                {
                    corrections.Add(new Correction(TargetCorrection.Overwrite, target, link, shaped.Mirror, shaped.SeriesId));
                }
            }
            else if (!target.IsCancelled && target.Kind == TargetEventKind.Mirror)
            {
                orphans.Add(new Correction(TargetCorrection.RemoveOrphan, target, null, null, null));
            }
        }

        foreach (var link in links)
        {
            if (link.State == LinkState.Active && !seen.Contains(link.TargetId)
                && link.StartUtc < window.EndUtc && link.EndUtc > window.StartUtc
                && mirrors.TryGetValue(link.SourceKey, out var shaped))
            {
                corrections.Add(new Correction(TargetCorrection.Recreate, null, link, shaped.Mirror, shaped.SeriesId));
            }
        }

        // An orphan of a source event whose mirror is recreated here may be the very mirror that the recreation adopts (a
        // run that wrote it and stopped before its link was saved): it waits for the next check.
        var recreated = corrections
            .Where(correction => correction.Kind == TargetCorrection.Recreate)
            .Select(correction => RunValues.SourceKeyHash(correction.Link!.SourceKey))
            .ToHashSet(StringComparer.Ordinal);
        orphans.RemoveAll(orphan => orphan.Listed!.SourceKeyHash is { } hash && recreated.Contains(hash));
        OrphansKept? kept = null;
        if (orphans.Count > 0)
        {
            // The guard (REQ-028) counts per run: the orphans with what the run removed already.
            var inside = await _links.CountActiveOverlappingAsync(run.FlowId, window, CancellationToken.None);
            var threshold = GuardStep.Threshold(run.Guard.Settings, inside);
            if (orphans.Count + run.Total.Removed > threshold)
            {
                LogOrphansKept(_logger, run.FlowId, run.Run.Id, orphans.Count, threshold);
                kept = new OrphansKept(orphans.Count, threshold);
            }
            else
            {
                corrections.AddRange(orphans);
            }
        }

        return (corrections, kept);
    }

    // False when the check ends at this correction.
    private async Task<bool> CorrectAsync(RunState run, Correction correction, CancellationToken cancellationToken)
    {
        var chain = run.Chain!;
        if (correction.Kind == TargetCorrection.RemoveOrphan && await _links.FollowsTargetAsync(run.FlowId, correction.Listed!.Id, CancellationToken.None))
        {
            // A link follows it by now: no orphan.
            return true;
        }

        var tally = run.Tally(chain.Action.Id);
        tally.Counts.Read++;
        var started = _timeProvider.GetTimestamp();
        ApplyOutcome outcome;
        try
        {
            // Not cancelled by the stopping application: a write once sent is awaited, so its link can be saved.
            outcome = await chain.ActionNode.CheckAsync(
                new CheckRequest(
                    chain.Action.ConnectionId,
                    chain.Action.Settings,
                    run.FlowId,
                    correction.Kind,
                    correction.Listed,
                    correction.Link?.SourceKey,
                    correction.Mirror,
                    correction.Link is { } link ? Entry(link, correction.Mirror!) : null),
                run.Context,
                CancellationToken.None);
        }
        catch (OperationCanceledException) when (run.Stopping.IsCancellationRequested)
        {
            run.Interrupt();
            return false;
        }
        catch (Exception exception)
        {
            LogItemThrew(_logger, run.FlowId, exception.GetType().Name);
            outcome = new ApplyOutcome.Failed(RunValues.Thrown(Step, exception));
        }
        finally
        {
            tally.Duration += _timeProvider.GetElapsedTime(started);
        }

        if (outcome is ApplyOutcome.Removed or ApplyOutcome.Updated or ApplyOutcome.Recreated or ApplyOutcome.Created)
        {
            await _hooks.AtAsync(RunHook.AfterTargetWrite, run.FlowId, cancellationToken);
        }

        switch (outcome)
        {
            case ApplyOutcome.Stop { Reason: StopReason.ThrottleBudgetSpent }:
                LogThrottled(_logger, run.FlowId);
                return false;
            case ApplyOutcome.Stop stop:
                run.Stop(stop.Reason, chain.Action.Id);
                return false;
            case ApplyOutcome.Failed failed:
                return await SaveAsync(run, correction, RunItemAction.Failed, null, failed.ErrorCode);
            case ApplyOutcome.Removed when correction.Kind == TargetCorrection.RemoveOrphan:
                return await SaveAsync(run, correction, RunItemAction.Removed, null, null);
            case ApplyOutcome.Updated { Link: var entry }:
                return await SaveAsync(run, correction, RunItemAction.Updated, entry, null);
            case ApplyOutcome.Recreated { Link: var entry }:
                return await SaveAsync(run, correction, RunItemAction.Recreated, entry, null);
            case ApplyOutcome.Created { Link: var entry }:
                return await SaveAsync(run, correction, RunItemAction.Recreated, entry, null);
            case ApplyOutcome.Unchanged:
                // The target holds what the link says; the link keeps its content hash, which may be older than the
                // run's shaped event when the apply failed to write it.
                return true;
            default:
                return await SaveAsync(run, correction, RunItemAction.Failed, null, $"{Step}.unexpected");
        }
    }

    // The correction's link, run item and counts in one transaction. A link the run no longer finds active (changed
    // since the plan) keeps what it holds; the run item still says what happened on the target.
    private async Task<bool> SaveAsync(RunState run, Correction correction, RunItemAction? action, LinkEntry? entry, string? errorCode)
    {
        if (!_lease.IsHeld)
        {
            run.Interrupt();
            return false;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        Link? link = null;
        if (correction.Link is { } planned)
        {
            link = await _links.FindAsync(run.FlowId, planned.SourceKey, CancellationToken.None);
            if (entry is not null && link is { State: LinkState.Active })
            {
                link.Apply(entry with { SeriesId = correction.SeriesId, ChangeKey = link.ChangeKey }, correction.Mirror!.Mark, now);
            }
        }

        if (action is { } recorded)
        {
            var nodeId = run.Chain!.Action.Id;
            var sourceKeyHash = correction.Link is { } source ? RunValues.SourceKeyHash(source.SourceKey) : correction.Listed?.SourceKeyHash ?? "";
            var item = new RunItem(Guid.NewGuid(), run.Run.Id, run.NextItemPosition++, now, recorded, link?.Id, nodeId, sourceKeyHash)
            {
                EventStartUtc = correction.Link?.StartUtc ?? correction.Listed?.StartUtc,
                Title = _recordsContent ? correction.Mirror?.RecordedTitle : null,
                ErrorCode = errorCode is null ? null : RunValues.Code(errorCode),
                Note = recorded switch
                {
                    RunItemAction.Updated => RunItemNotes.EditedInGoogle,
                    RunItemAction.Recreated => RunItemNotes.DeletedInGoogle,
                    RunItemAction.Removed => RunItemNotes.Orphan,
                    _ => null,
                },
            };
            _runs.AddItem(item);
            Count(run, nodeId, recorded);
        }

        if (!run.RunSaved)
        {
            _runs.Add(run.Run);
        }

        // Not cancelled, as every per-item save: what the target holds now must reach the link store.
        await _unitOfWork.SaveChangesAsync(CancellationToken.None);
        run.RunSaved = true;
        _unitOfWork.DiscardChanges();
        await _hooks.AtAsync(RunHook.AfterLinkSaved, run.FlowId, CancellationToken.None);
        return true;
    }

    // The link as the action sees it; its hash is the run's shaped event's, which the apply has just made it.
    private static LinkEntry Entry(CheckedLink link, MirrorEvent mirror) => new()
    {
        TargetId = link.TargetId,
        Generation = link.Generation,
        ContentHash = mirror.ContentHash,
        Etag = link.Etag,
        StartUtc = link.StartUtc,
        EndUtc = link.EndUtc,
    };

    private static void Count(RunState run, string nodeId, RunItemAction action)
    {
        var counts = run.Tally(nodeId).Counts;
        switch (action)
        {
            case RunItemAction.Updated:
                counts.Updated++;
                run.Total.Updated++;
                break;
            case RunItemAction.Recreated:
                counts.Recreated++;
                run.Total.Recreated++;
                break;
            case RunItemAction.Removed:
                counts.Removed++;
                run.Total.Removed++;
                break;
            case RunItemAction.Failed:
                counts.Failed++;
                run.Total.Failed++;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, "Not an action of the target check.");
        }
    }

    private readonly record struct OrphansKept(int Count, int Threshold);

    private sealed record Correction(TargetCorrection Kind, TargetEvent? Listed, CheckedLink? Link, MirrorEvent? Mirror, string? SeriesId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The target check of flow {FlowId} could not list the target to its end ({Code}); nothing is changed, and the next re-baseline checks again")]
    private static partial void LogListIncomplete(ILogger logger, Guid flowId, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The target check of flow {FlowId} threw {ExceptionType} while listing the target; nothing is changed")]
    private static partial void LogListThrew(ILogger logger, Guid flowId, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The target check of flow {FlowId} spent the run's throttle budget; the next re-baseline checks the rest")]
    private static partial void LogThrottled(ILogger logger, Guid flowId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Run {RunId} of flow {FlowId} found {Count} events of the flow that no link follows, above the guard's threshold of {Threshold} with the run's removals; none is removed")]
    private static partial void LogOrphansKept(ILogger logger, Guid flowId, Guid runId, int count, int threshold);

    // The type only: an exception's message may hold the item's content.
    [LoggerMessage(Level = LogLevel.Warning, Message = "The action of flow {FlowId} threw {ExceptionType} in the target check; the item is recorded as failed")]
    private static partial void LogItemThrew(ILogger logger, Guid flowId, string exceptionType);
}

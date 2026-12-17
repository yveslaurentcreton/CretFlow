using System.Globalization;
using CretFlow.Api.Data;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Runs;

// Applies the shaped items one by one, each in its own transaction (DEC-013, exception 3): after a write the target
// accepted, the link, the run item and the removal from the retry set are saved together; a failed item is saved to the
// retry set together with its run item. An upsert whose hash equals its active link's makes no action call and records
// nothing. A stop ends the run at once. Before every write, to the target or to the database, the instance lease must
// still be held; once the application is stopping, no new item starts, but a write already sent is awaited and saved.
// An exception the action throws for an item, or a processor threw in ShapeStep, fails that item like a Failed answer:
// run item and retry set, coded with the step and the exception's type; the run's own cancellation interrupts it.
internal sealed partial class ApplyStep(
    ILinkRepository links,
    IRetryItemRepository retryItems,
    IRunRepository runs,
    IUnitOfWork unitOfWork,
    InstanceLeaseHolder lease,
    IRunHooks hooks,
    RunProgress progress,
    TimeProvider timeProvider,
    ILogger<ApplyStep> logger,
    FlowFailureAttention attention) : IRunStep
{
    public const string Step = "apply";

    private readonly ILogger<ApplyStep> _logger = logger;
    private readonly ILinkRepository _links = links;
    private readonly IRetryItemRepository _retryItems = retryItems;
    private readonly IRunRepository _runs = runs;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly IRunHooks _hooks = hooks;
    private readonly RunProgress _progress = progress;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly FlowFailureAttention _attention = attention;
    private bool _recordsContent;
    private DateTime? _contentSince;

    public async Task RunAsync(RunState run, CancellationToken cancellationToken)
    {
        var titleRetentionDays = await _runs.TitleRetentionDaysAsync(cancellationToken);
        _recordsContent = titleRetentionDays > 0;
        _contentSince = _recordsContent ? Now.AddDays(-titleRetentionDays) : null;
        _unitOfWork.DiscardChanges();
        run.Tally(run.Chain!.Action.Id).Reached = true;
        foreach (var item in run.Items)
        {
            if (run.Stopping.IsCancellationRequested || !_lease.IsHeld)
            {
                run.Interrupt();
                return;
            }

            if (!await ApplyAsync(run, item, cancellationToken))
            {
                return;
            }

            _progress.AddApplied(run.FlowId);
        }
    }

    // False when the run ended at this item.
    private async Task<bool> ApplyAsync(RunState run, PlannedItem item, CancellationToken cancellationToken)
    {
        var chain = run.Chain!;
        var sourceKey = item.Source.SourceKey;
        var link = await _links.FindAsync(run.FlowId, sourceKey, CancellationToken.None);
        var active = link is { State: LinkState.Active } ? link : null;
        switch (item.Source)
        {
            case SourceUpsert upsert when item.FailedAt is { } failedAt:
                return await RecordFailureAsync(run, item, failedAt, RetryOperation.Upsert, item.ErrorCode!, active, upsert.Event.StartUtc, cancellationToken);
            case SourceUnreadable unreadable:
                return await RecordFailureAsync(run, item, chain.Trigger.Id, RetryOperation.Read, unreadable.ErrorCode, active, active?.StartUtc, cancellationToken);
            case SourceRemoval when active is null:
                return await SettleAsync(run, sourceKey);
            case SourceRemoval:
                return await CallActionAsync(run, item, null, link, active, active.StartUtc, cancellationToken);
            case SourceUpsert upsert when item.Shape is MirrorEvent mirror:
                if (active is not null && active.ContentHash == mirror.ContentHash)
                {
                    return await SettleAsync(run, sourceKey);
                }

                return await CallActionAsync(run, item, mirror, link, active, upsert.Event.StartUtc, cancellationToken);
            case SourceUpsert upsert when active is not null:
                // Filtered out, with a mirror: the mirror goes.
                return await CallActionAsync(run, item, null, link, active, upsert.Event.StartUtc, cancellationToken);
            case SourceUpsert upsert:
                return await RecordSkippedAsync(run, item.FilteredBy!, sourceKey, upsert.Event.StartUtc, cancellationToken);
            default:
                throw new InvalidOperationException($"The run does not know the item {item.Source.GetType().Name}.");
        }
    }

    private async Task<bool> CallActionAsync(RunState run, PlannedItem item, MirrorEvent? mirror, Link? link, Link? active, DateTime eventStart, CancellationToken cancellationToken)
    {
        var chain = run.Chain!;
        if (run.Batch!.IsSnapshot)
        {
            await _hooks.AtAsync(RunHook.DuringRebaselineApply, run.FlowId, cancellationToken);
        }

        if (!_lease.IsHeld)
        {
            run.Interrupt();
            return false;
        }

        var firstGeneration = mirror is not null && active is null ? await FirstGenerationAsync(run, item.Source.SourceKey, link) : 0;
        var tally = run.Tally(chain.Action.Id);
        tally.Counts.Read++;
        var started = _timeProvider.GetTimestamp();
        ApplyOutcome outcome;
        try
        {
            // Not cancelled by the stopping application: a write once sent is awaited, so its link can be saved.
            outcome = await chain.ActionNode.ApplyAsync(
                new ApplyRequest(chain.Action.ConnectionId, chain.Action.Settings, run.FlowId, item.Source.SourceKey, mirror, active?.ToEntry(), firstGeneration),
                run.Context,
                CancellationToken.None);
        }
        catch (OperationCanceledException) when (run.Stopping.IsCancellationRequested)
        {
            // The run's cancellation, not the item's failure.
            run.Interrupt();
            return false;
        }
        catch (Exception exception)
        {
            // An action that throws instead of answering fails this item, not the run. Its write may have reached the
            // target; the retry repeats it, which the action's apply table absorbs.
            LogItemThrew(_logger, run.FlowId, chain.Action.Id, exception.GetType().Name);
            outcome = new ApplyOutcome.Failed(RunValues.Thrown(Step, exception));
        }
        finally
        {
            tally.Duration += _timeProvider.GetElapsedTime(started);
        }

        switch (outcome)
        {
            case ApplyOutcome.Stop stop:
                run.Stop(stop.Reason, chain.Action.Id);
                return false;
            case ApplyOutcome.Failed failed:
                return await RecordFailureAsync(run, item, chain.Action.Id, mirror is null ? RetryOperation.Remove : RetryOperation.Upsert, failed.ErrorCode, active, eventStart, cancellationToken, mirror);
            case ApplyOutcome.Removed:
                await _hooks.AtAsync(RunHook.AfterTargetWrite, run.FlowId, cancellationToken);
                return await SaveRemovalAsync(run, item.Source.SourceKey, link, eventStart, cancellationToken);
            case ApplyOutcome.Created { Link: var entry }:
                await _hooks.AtAsync(RunHook.AfterTargetWrite, run.FlowId, cancellationToken);
                return await SaveWriteAsync(run, item.Source.SourceKey, RunItemAction.Created, Sourced(entry, item), mirror, link, eventStart, cancellationToken);
            case ApplyOutcome.Updated { Link: var entry }:
                await _hooks.AtAsync(RunHook.AfterTargetWrite, run.FlowId, cancellationToken);
                return await SaveWriteAsync(run, item.Source.SourceKey, RunItemAction.Updated, Sourced(entry, item), mirror, link, eventStart, cancellationToken);
            case ApplyOutcome.Recreated { Link: var entry }:
                await _hooks.AtAsync(RunHook.AfterTargetWrite, run.FlowId, cancellationToken);
                return await SaveWriteAsync(run, item.Source.SourceKey, RunItemAction.Recreated, Sourced(entry, item), mirror, link, eventStart, cancellationToken);
            case ApplyOutcome.Unchanged { Link: var entry }:
                return await SaveWriteAsync(run, item.Source.SourceKey, null, Sourced(entry, item), mirror, link, eventStart, cancellationToken);
            default:
                throw new InvalidOperationException($"The action answered {outcome.GetType().Name}, which the run does not know.");
        }
    }

    // Where a new mirror starts: at a retired link's own generation, whose mirror is still on the target; past the last
    // removed mirror of the source key (S-048), so that an event that comes back does not walk over its cancelled ids;
    // otherwise at 0.
    private async Task<int> FirstGenerationAsync(RunState run, string sourceKey, Link? link) =>
        link is not null ? link.Generation
        : await _links.RemovedGenerationAsync(run.FlowId, sourceKey, CancellationToken.None) is { } removed ? removed + 1
        : 0;

    // The series of the source event is the source's fact, which the action cannot know: the link keeps the one of the
    // upsert it applied, for the trigger's series reads (INodeRunContext.ActiveSourceKeysOfSeriesAsync).
    private static LinkEntry Sourced(LinkEntry entry, PlannedItem item) =>
        item.Source is SourceUpsert upsert ? entry with { SeriesId = upsert.Event.SeriesId } : entry;

    // A write the target accepted (action set), or an item the target already held as it should (action null: the link
    // is refreshed, nothing is recorded).
    private async Task<bool> SaveWriteAsync(RunState run, string sourceKey, RunItemAction? action, LinkEntry entry, MirrorEvent? mirror, Link? link, DateTime eventStart, CancellationToken cancellationToken)
    {
        if (!_lease.IsHeld)
        {
            run.Interrupt();
            return false;
        }

        var now = Now;
        var mark = mirror?.Mark ?? link?.Mark ?? MirrorMark.None;
        var isUpdate = link is { State: LinkState.Active } && action is RunItemAction.Updated or RunItemAction.Recreated;
        var earlier = isUpdate ? await _runs.LastRecordedFieldsAsync(link!.Id, CancellationToken.None) : null;
        if (link is null)
        {
            link = Link.Create(Guid.NewGuid(), run.FlowId, sourceKey, entry, mark, now);
            _links.Add(link);
            await _links.ForgetRemovedGenerationAsync(run.FlowId, sourceKey, CancellationToken.None);
        }
        else
        {
            link.Apply(entry, mark, now);
        }

        if (action is { } recorded)
        {
            var runItem = NewItem(run, recorded, link.Id, run.Chain!.Action.Id, sourceKey, eventStart, now);
            if (mirror is not null)
            {
                runItem.Title = _recordsContent ? mirror.RecordedTitle : null;
                runItem.Fields.AddRange(ChangedFields(mirror, earlier, isUpdate));
            }

            _runs.AddItem(runItem);
            Count(run, recorded);
        }

        await SaveAsync(run, () => RemoveRetryItemAsync(run, sourceKey));
        await _hooks.AtAsync(RunHook.AfterLinkSaved, run.FlowId, cancellationToken);
        return true;
    }

    // ApplyOutcome.Removed carries no link: the link the run passed in is the one that goes.
    private async Task<bool> SaveRemovalAsync(RunState run, string sourceKey, Link? link, DateTime eventStart, CancellationToken cancellationToken)
    {
        if (!_lease.IsHeld)
        {
            run.Interrupt();
            return false;
        }

        if (link is not null)
        {
            // The generation stays known after the link goes (S-048).
            await _links.KeepRemovedGenerationAsync(run.FlowId, sourceKey, link.Generation, Now, CancellationToken.None);
            _links.Remove(link);
        }

        _runs.AddItem(NewItem(run, RunItemAction.Removed, link?.Id, run.Chain!.Action.Id, sourceKey, eventStart, Now));
        Count(run, RunItemAction.Removed);
        await SaveAsync(run, () => RemoveRetryItemAsync(run, sourceKey));
        await _hooks.AtAsync(RunHook.AfterLinkSaved, run.FlowId, cancellationToken);
        return true;
    }

    private async Task<bool> RecordFailureAsync(RunState run, PlannedItem item, string nodeId, RetryOperation operation, string errorCode, Link? active, DateTime? eventStart, CancellationToken cancellationToken, MirrorEvent? mirror = null)
    {
        if (!_lease.IsHeld)
        {
            run.Interrupt();
            return false;
        }

        var now = Now;
        var code = RunValues.Code(errorCode);
        var sourceKey = item.Source.SourceKey;
        var runItem = NewItem(run, RunItemAction.Failed, active?.Id, nodeId, sourceKey, eventStart, now);
        runItem.ErrorCode = code;
        runItem.Title = _recordsContent ? mirror?.RecordedTitle : null;
        _runs.AddItem(runItem);
        run.Tally(nodeId).Counts.Failed++;
        run.Total.Failed++;
        await SaveAsync(run, async () =>
        {
            if (await _retryItems.FindAsync(run.FlowId, sourceKey, CancellationToken.None) is { } retry)
            {
                retry.RecordFailure(operation, code, eventStart, now);
                await _attention.FailedAsync(retry, now, CancellationToken.None);
            }
            else
            {
                _retryItems.Add(RetryItem.Create(Guid.NewGuid(), run.FlowId, sourceKey, operation, code, eventStart, now));
            }
        });
        await _hooks.AtAsync(RunHook.AfterLinkSaved, run.FlowId, cancellationToken);
        return true;
    }

    // Filtered out by a processor, with no mirror to remove: recorded at the processor that filtered it.
    private async Task<bool> RecordSkippedAsync(RunState run, string nodeId, string sourceKey, DateTime eventStart, CancellationToken cancellationToken)
    {
        if (!_lease.IsHeld)
        {
            run.Interrupt();
            return false;
        }

        _runs.AddItem(NewItem(run, RunItemAction.Skipped, null, nodeId, sourceKey, eventStart, Now));
        run.Tally(nodeId).Counts.Skipped++;
        run.Total.Skipped++;
        await SaveAsync(run, () => RemoveRetryItemAsync(run, sourceKey));
        await _hooks.AtAsync(RunHook.AfterLinkSaved, run.FlowId, cancellationToken);
        return true;
    }

    // An item that needs no write: its mirror already holds what the source says, or it is gone and has no mirror. Nothing
    // is recorded; an earlier failure of the key leaves the retry set, since nothing is left to try again.
    private async Task<bool> SettleAsync(RunState run, string sourceKey)
    {
        if (await _retryItems.FindAsync(run.FlowId, sourceKey, CancellationToken.None) is null)
        {
            _unitOfWork.DiscardChanges();
            return true;
        }

        if (!_lease.IsHeld)
        {
            run.Interrupt();
            return false;
        }

        await SaveAsync(run, () => RemoveRetryItemAsync(run, sourceKey));
        return true;
    }

    private async Task RemoveRetryItemAsync(RunState run, string sourceKey)
    {
        if (await _retryItems.FindAsync(run.FlowId, sourceKey, CancellationToken.None) is { } retry)
        {
            _retryItems.Remove(retry);
            await _attention.SettledAsync(retry, Now, CancellationToken.None);
        }
    }

    // One transaction per item; the run's row goes with its first item. Not cancelled: what the target holds now must
    // reach the link store. retrySet is what the item does to the retry set and, with it, to the flow's attention item
    // for its abandoned items. That item is the only row of the save with a version check (S-055), so a save that loses
    // has most often met an answer of the owner: "Retry" resolved the item at this moment and reset the abandoned items
    // with it. What the item read of the retry set and of the attention items is then forgotten, its part in them is
    // made again on what is stored now, and the save is made once more, with the item's link and its entry in the
    // activity as they are. The write to the target is not repeated. A save also loses when a row it updates or deletes
    // is gone, and then it loses again: the flow's rows went with the flow, which ends the run as interrupted
    // (ExecuteRun), or the daily retention deleted at that moment the generation kept for a removed mirror of the item's
    // key (RemovedMirror), which the save forgets or updates. Then the run ends past the executor, and the next run
    // applies the item once more (RunItemLostSaveTests).
    private async Task SaveAsync(RunState run, Func<Task> retrySet)
    {
        if (!run.RunSaved)
        {
            _runs.Add(run.Run);
        }

        await retrySet();
        try
        {
            await _unitOfWork.SaveChangesAsync(CancellationToken.None);
        }
        catch (ConcurrentUpdateException)
        {
            _attention.Forget();
            await retrySet();
            await _unitOfWork.SaveChangesAsync(CancellationToken.None);
        }

        run.RunSaved = true;
        _unitOfWork.DiscardChanges();
    }

    private static RunItem NewItem(RunState run, RunItemAction action, Guid? linkId, string nodeId, string sourceKey, DateTime? eventStart, DateTime now) =>
        new(Guid.NewGuid(), run.Run.Id, run.NextItemPosition++, now, action, linkId, nodeId, RunValues.SourceKeyHash(sourceKey)) { EventStartUtc = eventStart };

    private static void Count(RunState run, RunItemAction action)
    {
        var counts = run.Tally(run.Chain!.Action.Id).Counts;
        switch (action)
        {
            case RunItemAction.Created:
                counts.Created++;
                run.Total.Created++;
                break;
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
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, "Not an action of a write.");
        }
    }

    // A creation records every field with an empty before; an update or a recreation the fields that differ from what an
    // earlier item of the link recorded last. Title and location only when the shape gives them (the detail level) and
    // the title retention is not 0 (REQ-059). An earlier value that was not kept (cleared by the retention, past it, or
    // never stored) is no value to compare with: the field is recorded with its before not kept, never as changed from
    // empty, and later changes are recorded from it.
    private IEnumerable<RunItemField> ChangedFields(MirrorEvent mirror, EarlierRecord? earlier, bool isUpdate)
    {
        var current = new List<(RunItemFieldName Field, string Value)>
        {
            (RunItemFieldName.Time, Interval(mirror.Start, mirror.End)),
        };
        if (_recordsContent && mirror.RecordedTitle is { } title)
        {
            current.Add((RunItemFieldName.Title, title));
        }

        if (_recordsContent && mirror.RecordedLocation is { } location)
        {
            current.Add((RunItemFieldName.Location, location));
        }

        current.Add((RunItemFieldName.ResponseState, RunValues.Name(mirror.ResponseState)));
        foreach (var (field, value) in current)
        {
            if (!isUpdate)
            {
                yield return new RunItemField(field, null, value);
            }
            else if (earlier?.Fields.TryGetValue(field, out var recorded) == true && recorded.Value is { } before && IsKept(field, recorded.RecordedAt))
            {
                if (before != value)
                {
                    yield return new RunItemField(field, before, value);
                }
            }
            else if (earlier?.Fields.ContainsKey(field) == false && ReadActivityHistory.IsContent(field) && earlier.NewestTitleAt is { } at && IsKept(field, at))
            {
                // Content was recorded and kept at the newest earlier item, and this field was not: it was empty.
                yield return new RunItemField(field, null, value);
            }
            else
            {
                yield return new RunItemField(field, null, value, beforeKept: false);
            }
        }
    }

    private bool IsKept(RunItemFieldName field, DateTime recordedAt) =>
        !ReadActivityHistory.IsContent(field) || (_contentSince is { } since && recordedAt >= since);

    private static string Interval(MirrorTime start, MirrorTime end) => $"{Format(start)}/{Format(end)}";

    private static string Format(MirrorTime time) =>
        time.Utc is { } utc
            ? utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
            : time.Date!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private DateTime Now => _timeProvider.GetUtcNow().UtcDateTime;

    // The type only: an exception's message may hold the item's content.
    [LoggerMessage(Level = LogLevel.Warning, Message = "Action {NodeId} of flow {FlowId} threw {ExceptionType} for an item; the item goes to the retry set")]
    private static partial void LogItemThrew(ILogger logger, Guid flowId, string nodeId, string exceptionType);
}

using CretFlow.Api.Attention;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Runs;

// The attention items of a flow's retry set and of its pauses for Google's usage limit, a missing target calendar and a
// definition that cannot run, raised and resolved in the unit of work of
// the change they record, so an item changes in the same save as the retry item or the flow. Nothing here saves.
internal sealed class FlowFailureAttention(IAttentionItemRepository items, AttentionItems attention, IRetryItemRepository retryItems)
{
    // Google's reason for the daily usage limit, as the attention item names it.
    public const string QuotaExceeded = "quotaExceeded";

    private readonly IAttentionItemRepository _items = items;
    private readonly AttentionItems _attention = attention;
    private readonly IRetryItemRepository _retryItems = retryItems;

    // A retry item failed once more: once it is abandoned, the flow's item counts it among the flow's abandoned items.
    // The open item is read before the abandoned items are counted (S-055): the owner's "Retry" resolves the item and
    // resets those items in one save, so one that lands in between changes the very item this save writes. The save then
    // loses on the item's version and is made again, instead of opening an item with a count from before that answer.
    public async Task FailedAsync(RetryItem retry, DateTime now, CancellationToken cancellationToken)
    {
        if (!retry.Abandoned)
        {
            return;
        }

        var subject = AttentionSubject.Flow(retry.FlowId);
        var open = await _items.FindOpenAsync(AttentionKinds.FlowItemFailed, subject, cancellationToken);
        var count = await _retryItems.CountAbandonedAsync(retry.FlowId, retry.Id, cancellationToken) + 1;
        var details = new AttentionDetails { Action = AttentionActions.RetryItems, Count = count };
        if (open is null)
        {
            _items.Add(AttentionItem.Open(AttentionKinds.FlowItemFailed, subject, details, now));
        }
        else
        {
            open.SeeAgain(details, now);
        }
    }

    // Forgets what this unit of work read of the retry set and of the attention items, without saving it, so that what
    // an item of a run does to them is decided again on what is stored now (ApplyStep, after a save that lost).
    public void Forget()
    {
        _retryItems.Forget();
        _items.Forget();
    }

    // A retry item leaves the retry set: an abandoned one is no longer counted, and the last one resolves the item.
    public async Task SettledAsync(RetryItem retry, DateTime now, CancellationToken cancellationToken)
    {
        if (!retry.Abandoned)
        {
            return;
        }

        var subject = AttentionSubject.Flow(retry.FlowId);
        if (await _items.FindOpenAsync(AttentionKinds.FlowItemFailed, subject, cancellationToken) is not { } open)
        {
            return;
        }

        var count = await _retryItems.CountAbandonedAsync(retry.FlowId, retry.Id, cancellationToken);
        if (count == 0)
        {
            open.Resolve(now);
        }
        else
        {
            open.SeeAgain(open.Details with { Count = count }, now);
        }
    }

    // The owner asked to try every abandoned item again. True when the flow's item was open and is resolved.
    public Task<bool> RetriedAsync(Guid flowId, DateTime now, CancellationToken cancellationToken) =>
        _attention.ResolveAsync(AttentionKinds.FlowItemFailed, AttentionSubject.Flow(flowId), now, cancellationToken);

    // The run paused the flow: a Google usage limit, a missing target calendar and a definition that cannot run raise
    // their items; a pause that comes back after the owner's resume, the cause never gone in between, reopens the same
    // item (REQ-048). Held removals are raised by their own part, and a connection's pause has the connection's item
    // only.
    // lastSuccessAt is the flow's last run that moved its cursor, before this one: a pause that came back after the
    // owner's resume, with no such run since, reopens the item the resume resolved.
    public async Task PausedAsync(Guid flowId, PauseReason reason, DateTime? lastSuccessAt, DateTime now, CancellationToken cancellationToken)
    {
        var raised = reason switch
        {
            PauseReason.GoogleQuota => (AttentionKinds.FlowGoogleUsageLimit, new AttentionDetails { Reason = RunValues.Name(reason), ProviderCode = QuotaExceeded, Action = AttentionActions.ResumeFlow }),
            PauseReason.TargetCalendarMissing => (AttentionKinds.FlowTargetCalendarMissing, new AttentionDetails { Reason = RunValues.Name(reason), Action = AttentionActions.ResumeFlow }),
            PauseReason.DefinitionNotRunnable => (AttentionKinds.FlowDefinitionNotRunnable, new AttentionDetails { Reason = RunValues.Name(reason), Action = AttentionActions.ResumeFlow }),
            _ => ((string Kind, AttentionDetails Details)?)null,
        };
        if (raised is var (kind, details))
        {
            await _attention.RaiseAgainAsync(kind, AttentionSubject.Flow(flowId), details, lastSuccessAt, now, cancellationToken);
        }
    }

    // A run ended: one that could load its definition clears a definition that could not run, and one that moved the
    // cursor got past the target calendar, which is there again (for an item still open, as after a disable and enable).
    public async Task RunEndedAsync(Guid flowId, bool definitionRan, bool movesCursor, DateTime now, CancellationToken cancellationToken)
    {
        if (definitionRan)
        {
            await _attention.ResolveAsync(AttentionKinds.FlowDefinitionNotRunnable, AttentionSubject.Flow(flowId), now, cancellationToken);
        }

        if (movesCursor)
        {
            await _attention.ResolveAsync(AttentionKinds.FlowTargetCalendarMissing, AttentionSubject.Flow(flowId), now, cancellationToken);
        }
    }

    // The kinds of the pauses that the owner's resume answers.
    public static readonly IReadOnlyList<string> ResumeKinds = [AttentionKinds.FlowGoogleUsageLimit, AttentionKinds.FlowTargetCalendarMissing, AttentionKinds.FlowDefinitionNotRunnable];

    // Whether the flow has an open item that the owner's resume answers.
    public async Task<bool> AwaitsResumeAsync(Guid flowId, CancellationToken cancellationToken)
    {
        foreach (var kind in ResumeKinds)
        {
            if (await _attention.IsOpenAsync(kind, AttentionSubject.Flow(flowId), cancellationToken))
            {
                return true;
            }
        }

        return false;
    }

    // The owner resumed the flow: its pause's item is resolved; a run that finds the cause still there reopens it.
    public async Task ResumedAsync(Guid flowId, DateTime now, CancellationToken cancellationToken)
    {
        foreach (var kind in ResumeKinds)
        {
            await _attention.ResolveAsync(kind, AttentionSubject.Flow(flowId), now, cancellationToken);
        }
    }
}

// The one describer of the items about flows for the attention list (a second part for the same subject kind would
// override this one): the flow's name; for an open flow.itemFailed each abandoned item of the flow, read from the retry
// set, with its code and its event's start; for an open flow.removalsHeld the links that wait, grouped by series, each
// with its start and the title its run items last recorded within the title retention; for an open
// flow.targetCalendarMissing the action's calendar name and Google connection. Only ids, codes, times, that title and
// the calendar's name and the connection's label are read; the items themselves store no title.
internal sealed class FlowAttentionSubjects(CretFlowDbContext database, IRunRepository runs, NodeTypeCatalogue catalogue, TimeProvider timeProvider) : IAttentionSubjects
{
    private readonly CretFlowDbContext _database = database;
    private readonly IRunRepository _runs = runs;
    private readonly NodeTypeCatalogue _catalogue = catalogue;
    private readonly TimeProvider _timeProvider = timeProvider;

    public string SubjectKind => AttentionSubjectKinds.Flow;

    public async Task<IReadOnlyDictionary<Guid, AttentionItemDescription>> DescribeAsync(IReadOnlyList<AttentionItem> items, CancellationToken cancellationToken)
    {
        var flowIds = items.Select(item => item.SubjectId).Distinct().ToList();
        var names = await _database.Flows.AsNoTracking()
            .Where(flow => flowIds.Contains(flow.Id))
            .ToDictionaryAsync(flow => flow.Id, flow => flow.Name, cancellationToken);
        var failing = items.Where(item => IsOpen(item, AttentionKinds.FlowItemFailed)).Select(item => item.SubjectId).Distinct().ToList();
        var abandoned = failing.Count == 0 ? [] : await AbandonedAsync(failing, cancellationToken);
        var holding = items.Where(item => IsOpen(item, AttentionKinds.FlowRemovalsHeld)).Select(item => item.SubjectId).Distinct().ToList();
        var held = holding.Count == 0 ? [] : await HeldRemovalsAsync(holding, cancellationToken);
        var missing = items.Where(item => IsOpen(item, AttentionKinds.FlowTargetCalendarMissing)).Select(item => item.SubjectId).Distinct().ToList();
        var calendars = missing.Count == 0 ? [] : await TargetCalendarsAsync(missing, cancellationToken);
        return items.ToDictionary(
            item => item.Id,
            item => new AttentionItemDescription(
                names.GetValueOrDefault(item.SubjectId),
                null,
                null,
                null,
                FailedItems: IsOpen(item, AttentionKinds.FlowItemFailed) ? abandoned.GetValueOrDefault(item.SubjectId, []) : null,
                HeldRemovals: IsOpen(item, AttentionKinds.FlowRemovalsHeld) ? held.GetValueOrDefault(item.SubjectId, []) : null,
                TargetCalendar: IsOpen(item, AttentionKinds.FlowTargetCalendarMissing) ? calendars.GetValueOrDefault(item.SubjectId) : null));
    }

    // By flow: the action's calendar name (its calendarName setting) and connection, from the definition as it is now.
    private async Task<Dictionary<Guid, TargetCalendar>> TargetCalendarsAsync(List<Guid> flowIds, CancellationToken cancellationToken)
    {
        var definitions = await _database.Flows.AsNoTracking()
            .Where(flow => flowIds.Contains(flow.Id))
            .Select(flow => new { flow.Id, flow.DefinitionJson })
            .ToListAsync(cancellationToken);
        var actions = definitions
            .Select(flow => (flow.Id, Action: Action(flow.DefinitionJson)))
            .Where(flow => flow.Action is not null)
            .ToDictionary(flow => flow.Id, flow => flow.Action!);
        var connectionIds = actions.Values.Select(action => action.ConnectionId).OfType<Guid>().Distinct().ToList();
        var labels = await _database.Connections.AsNoTracking()
            .Where(connection => connectionIds.Contains(connection.Id))
            .ToDictionaryAsync(connection => connection.Id, connection => connection.Label, cancellationToken);
        return actions.ToDictionary(
            flow => flow.Key,
            flow => new TargetCalendar(
                flow.Value.Settings.ValueKind == System.Text.Json.JsonValueKind.Object && flow.Value.Settings.TryGetProperty("calendarName", out var name) && name.ValueKind == System.Text.Json.JsonValueKind.String ? name.GetString() : null,
                flow.Value.ConnectionId,
                flow.Value.ConnectionId is { } id ? labels.GetValueOrDefault(id) : null));
    }

    private FlowNode? Action(string definitionJson)
    {
        try
        {
            return FlowDefinition.FromJson(definitionJson).Nodes.FirstOrDefault(node => _catalogue.Find(node.Type)?.Kind is Connectors.Flows.NodeKind.Action);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static bool IsOpen(AttentionItem item, string kind) => item.IsOpen && item.Kind == kind;

    // By flow, the earliest event first; an item whose event's start no run knew comes last.
    private async Task<Dictionary<Guid, IReadOnlyList<AbandonedItem>>> AbandonedAsync(List<Guid> flowIds, CancellationToken cancellationToken)
    {
        var retryItems = await _database.RetryItems.AsNoTracking()
            .Where(item => flowIds.Contains(item.FlowId) && item.Abandoned)
            .Select(item => new { item.FlowId, item.LastErrorCode, item.EventStartUtc, item.SourceKey })
            .ToListAsync(cancellationToken);
        return retryItems
            .GroupBy(item => item.FlowId)
            .ToDictionary(
                flow => flow.Key,
                flow => (IReadOnlyList<AbandonedItem>)[.. flow
                    .OrderBy(item => item.EventStartUtc is null)
                    .ThenBy(item => item.EventStartUtc)
                    .ThenBy(item => item.SourceKey, StringComparer.Ordinal)
                    .Select(item => new AbandonedItem(item.LastErrorCode, item.EventStartUtc))]);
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

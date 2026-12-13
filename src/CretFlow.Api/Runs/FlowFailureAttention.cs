using CretFlow.Api.Attention;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Runs;

// The attention items of a flow's retry set and of its Google usage limit, raised and resolved in the unit of work of
// the change they record, so an item changes in the same save as the retry item or the flow. Nothing here saves.
internal sealed class FlowFailureAttention(IAttentionItemRepository items, AttentionItems attention, IRetryItemRepository retryItems)
{
    // Google's reason for the daily usage limit, as the attention item names it.
    public const string QuotaExceeded = "quotaExceeded";

    private readonly IAttentionItemRepository _items = items;
    private readonly AttentionItems _attention = attention;
    private readonly IRetryItemRepository _retryItems = retryItems;

    // A retry item failed once more: once it is abandoned, the flow's item counts it among the flow's abandoned items.
    public async Task FailedAsync(RetryItem retry, DateTime now, CancellationToken cancellationToken)
    {
        if (!retry.Abandoned)
        {
            return;
        }

        var count = await _retryItems.CountAbandonedAsync(retry.FlowId, retry.Id, cancellationToken) + 1;
        var details = new AttentionDetails { Action = AttentionActions.RetryItems, Count = count };
        await _attention.RaiseAsync(AttentionKinds.FlowItemFailed, AttentionSubject.Flow(retry.FlowId), details, now, cancellationToken);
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

    // The owner asked to try every abandoned item again.
    public Task RetriedAsync(Guid flowId, DateTime now, CancellationToken cancellationToken) =>
        _attention.ResolveAsync(AttentionKinds.FlowItemFailed, AttentionSubject.Flow(flowId), now, cancellationToken);

    // The run paused the flow: a Google usage limit raises its item; the other reasons are raised by their own parts.
    public async Task PausedAsync(Guid flowId, PauseReason reason, DateTime now, CancellationToken cancellationToken)
    {
        if (reason is PauseReason.GoogleQuota)
        {
            var details = new AttentionDetails { Reason = RunValues.Name(reason), ProviderCode = QuotaExceeded, Action = AttentionActions.ResumeFlow };
            await _attention.RaiseAsync(AttentionKinds.FlowGoogleUsageLimit, AttentionSubject.Flow(flowId), details, now, cancellationToken);
        }
    }

    // The owner resumed the flow.
    public Task ResumedAsync(Guid flowId, DateTime now, CancellationToken cancellationToken) =>
        _attention.ResolveAsync(AttentionKinds.FlowGoogleUsageLimit, AttentionSubject.Flow(flowId), now, cancellationToken);
}

// The one describer of the items about flows for the attention list (a second part for the same subject kind would
// override this one): the flow's name; for an open flow.itemFailed each abandoned item of the flow, read from the retry
// set, with its code and its event's start; for an open flow.removalsHeld the links that wait, grouped by series, each
// with its start and the title its run items last recorded within the title retention. Only ids, codes, times and that
// title are read; the items themselves store no title.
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
        var failing = items.Where(item => IsOpen(item, AttentionKinds.FlowItemFailed)).Select(item => item.SubjectId).Distinct().ToList();
        var abandoned = failing.Count == 0 ? [] : await AbandonedAsync(failing, cancellationToken);
        var holding = items.Where(item => IsOpen(item, AttentionKinds.FlowRemovalsHeld)).Select(item => item.SubjectId).Distinct().ToList();
        var held = holding.Count == 0 ? [] : await HeldRemovalsAsync(holding, cancellationToken);
        return items.ToDictionary(
            item => item.Id,
            item => new AttentionItemDescription(
                names.GetValueOrDefault(item.SubjectId),
                null,
                null,
                null,
                FailedItems: IsOpen(item, AttentionKinds.FlowItemFailed) ? abandoned.GetValueOrDefault(item.SubjectId, []) : null,
                HeldRemovals: IsOpen(item, AttentionKinds.FlowRemovalsHeld) ? held.GetValueOrDefault(item.SubjectId, []) : null));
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

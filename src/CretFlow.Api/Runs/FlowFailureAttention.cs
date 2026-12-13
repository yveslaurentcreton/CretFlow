using CretFlow.Api.Attention;
using CretFlow.Api.Flows;

namespace CretFlow.Api.Runs;

// The attention items of a flow's retry set and of its Google usage limit, raised and resolved in the unit of work of
// the change they record, so an item changes in the same save as the retry item or the flow. Nothing here saves.
internal sealed class FlowFailureAttention(IAttentionItemRepository items, AttentionItems attention)
{
    // Google's reason for the daily usage limit, as the attention item names it.
    public const string QuotaExceeded = "quotaExceeded";

    private readonly IAttentionItemRepository _items = items;
    private readonly AttentionItems _attention = attention;

    // A retry item failed once more: once it is abandoned, the flow's item lists it with its code and its event's start.
    public async Task FailedAsync(RetryItem retry, DateTime now, CancellationToken cancellationToken)
    {
        if (!retry.Abandoned)
        {
            return;
        }

        var subject = AttentionSubject.Flow(retry.FlowId);
        var open = await _items.FindOpenAsync(AttentionKinds.FlowItemFailed, subject, cancellationToken);
        var entries = Without(open, retry.Id).Append(new AttentionFailedItem(retry.Id, retry.LastErrorCode, retry.EventStartUtc)).ToList();
        var details = new AttentionDetails { Action = AttentionActions.RetryItems, FailedItems = entries };
        if (open is null)
        {
            _items.Add(AttentionItem.Open(AttentionKinds.FlowItemFailed, subject, details, now));
        }
        else
        {
            open.SeeAgain(details, now);
        }
    }

    // A retry item leaves the retry set: an abandoned one leaves the flow's item, which is resolved with its last entry.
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

        var entries = Without(open, retry.Id).ToList();
        if (entries.Count == 0)
        {
            open.Resolve(now);
        }
        else
        {
            open.SeeAgain(open.Details with { FailedItems = entries }, now);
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

    private static IEnumerable<AttentionFailedItem> Without(AttentionItem? open, Guid retryItemId) =>
        (open?.Details.FailedItems ?? []).Where(entry => entry.RetryItemId != retryItemId);
}

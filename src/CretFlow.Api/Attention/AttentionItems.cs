namespace CretFlow.Api.Attention;

// Raises and resolves attention items in the caller's unit of work, so an item changes in the same save as the
// condition it records. Nothing here saves.
internal sealed class AttentionItems(IAttentionItemRepository items)
{
    private readonly IAttentionItemRepository _items = items;

    // Opens the item, or updates when the open one was last seen and what it says. True when it opened the item.
    public async Task<bool> RaiseAsync(string kind, AttentionSubject subject, AttentionDetails details, DateTime now, CancellationToken cancellationToken)
    {
        if (await _items.FindOpenAsync(kind, subject, cancellationToken) is { } open)
        {
            open.SeeAgain(details, now);
            return false;
        }

        _items.Add(AttentionItem.Open(kind, subject, details, now));
        return true;
    }

    // As RaiseAsync, but a condition that came back without clearing since the item was resolved (the owner's action tried
    // again, and the condition was still there) reopens that item instead of opening a new one: one condition, one item.
    public async Task<bool> RaiseAgainAsync(string kind, AttentionSubject subject, AttentionDetails details, DateTime? clearedAt, DateTime now, CancellationToken cancellationToken)
    {
        if (await _items.FindOpenAsync(kind, subject, cancellationToken) is null
            && await _items.FindLastResolvedAsync(kind, subject, cancellationToken) is { } resolved
            && (clearedAt is null || clearedAt < resolved.ResolvedAt))
        {
            resolved.Reopen(now);
            resolved.SeeAgain(details, now);
            return false;
        }

        return await RaiseAsync(kind, subject, details, now, cancellationToken);
    }

    // The condition holds again: the open item, if any, was last seen now. Opens nothing.
    public async Task<bool> SeeAgainAsync(string kind, AttentionSubject subject, DateTime now, CancellationToken cancellationToken) =>
        await _items.FindOpenAsync(kind, subject, cancellationToken) is { } open && open.SeeAgain(details: null, now);

    public async Task<bool> IsOpenAsync(string kind, AttentionSubject subject, CancellationToken cancellationToken) =>
        await _items.FindOpenAsync(kind, subject, cancellationToken) is not null;

    // True when it resolved an open item.
    public async Task<bool> ResolveAsync(string kind, AttentionSubject subject, DateTime now, CancellationToken cancellationToken) =>
        await _items.FindOpenAsync(kind, subject, cancellationToken) is { } open && open.Resolve(now);

    // The subject is gone: nothing about it is left open.
    public async Task ResolveAllAsync(AttentionSubject subject, DateTime now, CancellationToken cancellationToken)
    {
        foreach (var item in await _items.ListOpenForSubjectAsync(subject, cancellationToken))
        {
            item.Resolve(now);
        }
    }
}

namespace CretFlow.Api.Attention;

// Raises and resolves attention items in the caller's unit of work, so an item changes in the same save as the
// condition it records. Nothing here saves.
internal sealed class AttentionItems(IAttentionItemRepository items)
{
    private readonly IAttentionItemRepository _items = items;

    // Opens the item, or updates when the open one was last seen and what it says.
    public async Task RaiseAsync(string kind, AttentionSubject subject, AttentionDetails details, DateTime now, CancellationToken cancellationToken)
    {
        if (await _items.FindOpenAsync(kind, subject, cancellationToken) is { } open)
        {
            open.SeeAgain(details, now);
            return;
        }

        _items.Add(AttentionItem.Open(kind, subject, details, now));
    }

    // The condition holds again: the open item, if any, was last seen now. Opens nothing.
    public async Task<bool> SeeAgainAsync(string kind, AttentionSubject subject, DateTime now, CancellationToken cancellationToken) =>
        await _items.FindOpenAsync(kind, subject, cancellationToken) is { } open && open.SeeAgain(details: null, now);

    public async Task ResolveAsync(string kind, AttentionSubject subject, DateTime now, CancellationToken cancellationToken)
    {
        if (await _items.FindOpenAsync(kind, subject, cancellationToken) is { } open)
        {
            open.Resolve(now);
        }
    }

    // The subject is gone: nothing about it is left open.
    public async Task ResolveAllAsync(AttentionSubject subject, DateTime now, CancellationToken cancellationToken)
    {
        foreach (var item in await _items.ListOpenForSubjectAsync(subject, cancellationToken))
        {
            item.Resolve(now);
        }
    }
}

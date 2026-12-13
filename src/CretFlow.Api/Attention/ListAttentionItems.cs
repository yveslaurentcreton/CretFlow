namespace CretFlow.Api.Attention;

// The open items, or the items resolved in the last 30 days, each with what its subject's part says about it: the
// subject's name, an explanation of a provider's code, and the action that resolves it.
internal sealed class ListAttentionItems(IAttentionItemRepository items, IEnumerable<IAttentionSubjects> subjects, TimeProvider timeProvider)
{
    private readonly IAttentionItemRepository _items = items;
    private readonly IEnumerable<IAttentionSubjects> _subjects = subjects;
    private readonly TimeProvider _timeProvider = timeProvider;

    public async Task<IReadOnlyList<DescribedAttentionItem>> ExecuteAsync(AttentionItemState state, CancellationToken cancellationToken)
    {
        var items = state is AttentionItemState.Open
            ? await _items.ListOpenAsync(cancellationToken)
            : await _items.ListResolvedSinceAsync(_timeProvider.GetUtcNow().UtcDateTime - AttentionItem.ResolvedRetention, cancellationToken);
        var descriptions = new Dictionary<Guid, AttentionItemDescription>();
        foreach (var part in _subjects)
        {
            foreach (var (id, description) in await part.DescribeAsync([.. items.Where(item => item.SubjectKind == part.SubjectKind)], cancellationToken))
            {
                descriptions[id] = description;
            }
        }

        return [.. items.Select(item => new DescribedAttentionItem(item, descriptions.GetValueOrDefault(item.Id)))];
    }
}

internal enum AttentionItemState
{
    Open,
    Resolved,
}

internal sealed record DescribedAttentionItem(AttentionItem Item, AttentionItemDescription? Description);

// SubjectName is null for a subject that no longer exists. Explanation, ExplanationAction and GuideSection explain the
// provider's code where the part knows it. HeldRemovals lists the links whose removal the guard holds, by series.
internal sealed record AttentionItemDescription(string? SubjectName, string? Explanation, string? ExplanationAction, string? GuideSection, IReadOnlyList<HeldRemovalGroup>? HeldRemovals = null);

// The held removals of one series (SeriesId null: single events), each with its start and the title its run items last
// recorded, when that is still within the title retention.
internal sealed record HeldRemovalGroup(string? SeriesId, IReadOnlyList<HeldRemoval> Events);

internal sealed record HeldRemoval(Guid LinkId, DateTime StartUtc, string? Title);

// A part that raises items about its subjects describes them for the list; the Attention part does not know them.
internal interface IAttentionSubjects
{
    string SubjectKind { get; }

    // By item id.
    Task<IReadOnlyDictionary<Guid, AttentionItemDescription>> DescribeAsync(IReadOnlyList<AttentionItem> items, CancellationToken cancellationToken);
}

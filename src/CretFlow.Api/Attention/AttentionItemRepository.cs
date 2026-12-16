using CretFlow.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Attention;

internal interface IAttentionItemRepository
{
    // The open item of this kind for this subject, also one added in this unit of work and not yet saved.
    Task<AttentionItem?> FindOpenAsync(string kind, AttentionSubject subject, CancellationToken cancellationToken);

    Task<IReadOnlyList<AttentionItem>> ListOpenForSubjectAsync(AttentionSubject subject, CancellationToken cancellationToken);

    // The item of this kind for this subject resolved last, if any is still kept.
    Task<AttentionItem?> FindLastResolvedAsync(string kind, AttentionSubject subject, CancellationToken cancellationToken);

    // Open items, the latest seen first.
    Task<IReadOnlyList<AttentionItem>> ListOpenAsync(CancellationToken cancellationToken);

    // Items resolved at or after the given time, the latest resolved first.
    Task<IReadOnlyList<AttentionItem>> ListResolvedSinceAsync(DateTime resolvedSince, CancellationToken cancellationToken);

    Task<IReadOnlyList<AttentionItem>> ListResolvedBeforeAsync(DateTime resolvedBefore, CancellationToken cancellationToken);

    void Add(AttentionItem item);

    void Remove(AttentionItem item);

    // Forgets the items this unit of work read, added or changed, without saving them: the next read sees them as they
    // are stored then. For a writer whose save lost on an item's version and that decides the item again within the
    // same unit of work.
    void Forget();
}

internal sealed class AttentionItemRepository(CretFlowDbContext database) : IAttentionItemRepository
{
    private readonly CretFlowDbContext _database = database;

    public async Task<AttentionItem?> FindOpenAsync(string kind, AttentionSubject subject, CancellationToken cancellationToken) =>
        _database.AttentionItems.Local.FirstOrDefault(item => item.IsOpen && item.Kind == kind && item.Subject == subject)
        ?? await _database.AttentionItems.FirstOrDefaultAsync(
            item => item.ResolvedAt == null && item.Kind == kind && item.SubjectKind == subject.Kind && item.SubjectId == subject.Id,
            cancellationToken);

    public async Task<IReadOnlyList<AttentionItem>> ListOpenForSubjectAsync(AttentionSubject subject, CancellationToken cancellationToken) =>
        await _database.AttentionItems
            .Where(item => item.ResolvedAt == null && item.SubjectKind == subject.Kind && item.SubjectId == subject.Id)
            .ToListAsync(cancellationToken);

    public Task<AttentionItem?> FindLastResolvedAsync(string kind, AttentionSubject subject, CancellationToken cancellationToken) =>
        _database.AttentionItems
            .Where(item => item.ResolvedAt != null && item.Kind == kind && item.SubjectKind == subject.Kind && item.SubjectId == subject.Id)
            .OrderByDescending(item => item.ResolvedAt)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<AttentionItem>> ListOpenAsync(CancellationToken cancellationToken) =>
        await _database.AttentionItems.Where(item => item.ResolvedAt == null).OrderByDescending(item => item.LastSeenAt).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<AttentionItem>> ListResolvedSinceAsync(DateTime resolvedSince, CancellationToken cancellationToken) =>
        await _database.AttentionItems.Where(item => item.ResolvedAt >= resolvedSince).OrderByDescending(item => item.ResolvedAt).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<AttentionItem>> ListResolvedBeforeAsync(DateTime resolvedBefore, CancellationToken cancellationToken) =>
        await _database.AttentionItems.Where(item => item.ResolvedAt < resolvedBefore).ToListAsync(cancellationToken);

    public void Add(AttentionItem item) => _database.AttentionItems.Add(item);

    public void Remove(AttentionItem item) => _database.AttentionItems.Remove(item);

    public void Forget()
    {
        foreach (var entry in _database.ChangeTracker.Entries<AttentionItem>().ToList())
        {
            entry.State = EntityState.Detached;
        }
    }
}

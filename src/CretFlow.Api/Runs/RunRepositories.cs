using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Runs;

internal interface ILinkRepository
{
    // The flow's link for the source key, active or retired.
    Task<Link?> FindAsync(Guid flowId, string sourceKey, CancellationToken cancellationToken);

    Task<bool> HasActiveLinkAsync(Guid flowId, string sourceKey, CancellationToken cancellationToken);

    // The source keys of the flow's active links of one series.
    Task<IReadOnlyList<string>> ActiveSourceKeysOfSeriesAsync(Guid flowId, string seriesId, CancellationToken cancellationToken);

    // The flow's active links as the reconcile and the guard compare them, untracked; with sourceKeys, only those.
    Task<IReadOnlyList<ActiveLink>> ListActiveAsync(Guid flowId, IReadOnlyCollection<string>? sourceKeys, CancellationToken cancellationToken);

    // The flow's active links that overlap the window: the base of the guard's percentage.
    Task<int> CountActiveOverlappingAsync(Guid flowId, SourceWindow window, CancellationToken cancellationToken);

    // The flow's links whose removal the guard held, tracked.
    Task<IReadOnlyList<Link>> ListHeldAsync(Guid flowId, CancellationToken cancellationToken);

    // The flow's links of the given ids, tracked.
    Task<IReadOnlyList<Link>> ListAsync(Guid flowId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    // The flow's links, active and retired, as the target check compares them, untracked.
    Task<IReadOnlyList<CheckedLink>> ListForCheckAsync(Guid flowId, CancellationToken cancellationToken);

    // Whether a link of the flow, active or retired, follows the target event.
    Task<bool> FollowsTargetAsync(Guid flowId, string targetId, CancellationToken cancellationToken);

    // The generation of the last removed mirror of the source key, or null (S-048).
    Task<int?> RemovedGenerationAsync(Guid flowId, string sourceKey, CancellationToken cancellationToken);

    // Keeps the generation of a mirror whose link is removed, with when, in the same save as the removal.
    Task KeepRemovedGenerationAsync(Guid flowId, string sourceKey, int generation, DateTime removedAt, CancellationToken cancellationToken);

    // Forgets it once a new link of the source key is made, in the same save.
    Task ForgetRemovedGenerationAsync(Guid flowId, string sourceKey, CancellationToken cancellationToken);

    void Add(Link link);

    void Remove(Link link);
}

internal interface IRetryItemRepository
{
    Task<RetryItem?> FindAsync(Guid flowId, string sourceKey, CancellationToken cancellationToken);

    // The flow's items that are not abandoned and whose next attempt has passed, the longest due first.
    Task<IReadOnlyList<RetryItem>> ListDueAsync(Guid flowId, DateTime now, int limit, CancellationToken cancellationToken);

    Task<IReadOnlyList<RetryItem>> ListAbandonedAsync(Guid flowId, CancellationToken cancellationToken);

    // The flow's abandoned items as stored, the one given left out.
    Task<int> CountAbandonedAsync(Guid flowId, Guid except, CancellationToken cancellationToken);

    void Add(RetryItem item);

    void Remove(RetryItem item);

    // Forgets the retry items this unit of work read, added or changed, without saving them: the next read sees them as
    // they are stored then (S-055).
    void Forget();
}

internal interface IRunRepository
{
    Task<Run?> FindAsync(Guid id, CancellationToken cancellationToken);

    // For each field, the value an earlier item of the link recorded last, and when; a field never recorded is missing.
    // Null when no earlier item of the link is stored.
    Task<EarlierRecord?> LastRecordedFieldsAsync(Guid linkId, CancellationToken cancellationToken);

    // The global title retention of FlowDefaults: 0 means titles and locations are never recorded (REQ-059).
    Task<int> TitleRetentionDaysAsync(CancellationToken cancellationToken);

    void Add(Run run);

    void AddNode(RunNode node);

    void AddItem(RunItem item);
}

internal sealed class LinkRepository(CretFlowDbContext database) : ILinkRepository
{
    private readonly CretFlowDbContext _database = database;

    public Task<Link?> FindAsync(Guid flowId, string sourceKey, CancellationToken cancellationToken) =>
        _database.Links.FirstOrDefaultAsync(link => link.FlowId == flowId && link.SourceKey == sourceKey, cancellationToken);

    public Task<bool> HasActiveLinkAsync(Guid flowId, string sourceKey, CancellationToken cancellationToken) =>
        _database.Links.AnyAsync(link => link.FlowId == flowId && link.SourceKey == sourceKey && link.State == LinkState.Active, cancellationToken);

    public async Task<IReadOnlyList<string>> ActiveSourceKeysOfSeriesAsync(Guid flowId, string seriesId, CancellationToken cancellationToken) =>
        await _database.Links
            .Where(link => link.FlowId == flowId && link.SeriesId == seriesId && link.State == LinkState.Active)
            .Select(link => link.SourceKey)
            .OrderBy(sourceKey => sourceKey)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ActiveLink>> ListActiveAsync(Guid flowId, IReadOnlyCollection<string>? sourceKeys, CancellationToken cancellationToken)
    {
        var active = _database.Links.AsNoTracking().Where(link => link.FlowId == flowId && link.State == LinkState.Active);
        if (sourceKeys is not null)
        {
            active = active.Where(link => sourceKeys.Contains(link.SourceKey));
        }

        return await active
            .OrderBy(link => link.StartUtc)
            .ThenBy(link => link.SourceKey)
            .Select(link => new ActiveLink(link.Id, link.SourceKey, link.StartUtc, link.EndUtc, link.SeriesId, link.HeldForRemovalAt != null))
            .ToListAsync(cancellationToken);
    }

    public Task<int> CountActiveOverlappingAsync(Guid flowId, SourceWindow window, CancellationToken cancellationToken) =>
        _database.Links.CountAsync(
            link => link.FlowId == flowId && link.State == LinkState.Active && link.StartUtc < window.EndUtc && link.EndUtc > window.StartUtc,
            cancellationToken);

    public async Task<IReadOnlyList<Link>> ListHeldAsync(Guid flowId, CancellationToken cancellationToken) =>
        await _database.Links.Where(link => link.FlowId == flowId && link.HeldForRemovalAt != null).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Link>> ListAsync(Guid flowId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        await _database.Links.Where(link => link.FlowId == flowId && ids.Contains(link.Id)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<CheckedLink>> ListForCheckAsync(Guid flowId, CancellationToken cancellationToken) =>
        await _database.Links.AsNoTracking()
            .Where(link => link.FlowId == flowId)
            .OrderBy(link => link.StartUtc)
            .ThenBy(link => link.SourceKey)
            .Select(link => new CheckedLink(link.SourceKey, link.TargetId, link.Generation, link.Etag, link.StartUtc, link.EndUtc, link.State))
            .ToListAsync(cancellationToken);

    public Task<bool> FollowsTargetAsync(Guid flowId, string targetId, CancellationToken cancellationToken) =>
        _database.Links.AnyAsync(link => link.FlowId == flowId && link.TargetId == targetId, cancellationToken);

    public async Task<int?> RemovedGenerationAsync(Guid flowId, string sourceKey, CancellationToken cancellationToken) =>
        await _database.RemovedMirrors.AsNoTracking()
            .Where(removed => removed.FlowId == flowId && removed.SourceKey == sourceKey)
            .Select(removed => (int?)removed.Generation)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task KeepRemovedGenerationAsync(Guid flowId, string sourceKey, int generation, DateTime removedAt, CancellationToken cancellationToken)
    {
        if (await _database.RemovedMirrors.FirstOrDefaultAsync(removed => removed.FlowId == flowId && removed.SourceKey == sourceKey, cancellationToken) is { } kept)
        {
            kept.Removed(generation, removedAt);
        }
        else
        {
            _database.RemovedMirrors.Add(new RemovedMirror(flowId, sourceKey, generation, removedAt));
        }
    }

    public async Task ForgetRemovedGenerationAsync(Guid flowId, string sourceKey, CancellationToken cancellationToken)
    {
        if (await _database.RemovedMirrors.FirstOrDefaultAsync(removed => removed.FlowId == flowId && removed.SourceKey == sourceKey, cancellationToken) is { } kept)
        {
            _database.RemovedMirrors.Remove(kept);
        }
    }

    public void Add(Link link) => _database.Links.Add(link);

    public void Remove(Link link) => _database.Links.Remove(link);
}

internal sealed class RetryItemRepository(CretFlowDbContext database) : IRetryItemRepository
{
    private readonly CretFlowDbContext _database = database;

    public Task<RetryItem?> FindAsync(Guid flowId, string sourceKey, CancellationToken cancellationToken) =>
        _database.RetryItems.FirstOrDefaultAsync(item => item.FlowId == flowId && item.SourceKey == sourceKey, cancellationToken);

    public async Task<IReadOnlyList<RetryItem>> ListDueAsync(Guid flowId, DateTime now, int limit, CancellationToken cancellationToken) =>
        await _database.RetryItems
            .Where(item => item.FlowId == flowId && !item.Abandoned && item.NextAttemptAt <= now)
            .OrderBy(item => item.NextAttemptAt)
            .ThenBy(item => item.SourceKey)
            .Take(limit)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<RetryItem>> ListAbandonedAsync(Guid flowId, CancellationToken cancellationToken) =>
        await _database.RetryItems.Where(item => item.FlowId == flowId && item.Abandoned).ToListAsync(cancellationToken);

    public Task<int> CountAbandonedAsync(Guid flowId, Guid except, CancellationToken cancellationToken) =>
        _database.RetryItems.CountAsync(item => item.FlowId == flowId && item.Abandoned && item.Id != except, cancellationToken);

    public void Add(RetryItem item) => _database.RetryItems.Add(item);

    public void Remove(RetryItem item) => _database.RetryItems.Remove(item);

    public void Forget()
    {
        foreach (var entry in _database.ChangeTracker.Entries<RetryItem>().ToList())
        {
            entry.State = EntityState.Detached;
        }
    }
}

internal sealed class RunRepository(CretFlowDbContext database) : IRunRepository
{
    private readonly CretFlowDbContext _database = database;

    public Task<Run?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        _database.Runs.FirstOrDefaultAsync(run => run.Id == id, cancellationToken);

    public async Task<EarlierRecord?> LastRecordedFieldsAsync(Guid linkId, CancellationToken cancellationToken)
    {
        var writes = _database.RunItems.Where(item => item.LinkId == linkId
            && (item.Action == RunItemAction.Created || item.Action == RunItemAction.Updated || item.Action == RunItemAction.Recreated));
        var newest = await writes
            .OrderByDescending(item => item.RecordedAt)
            .ThenByDescending(item => item.Position)
            .Select(item => new { item.RecordedAt, item.Title })
            .FirstOrDefaultAsync(cancellationToken);
        if (newest is null)
        {
            return null;
        }

        // Only while the creation is stored do the stored items tell every value since then: the run retention deletes
        // the oldest runs first.
        var createdStored = await writes.AnyAsync(item => item.Action == RunItemAction.Created, cancellationToken);

        var recorded = await (
            from item in _database.RunItems
            where item.LinkId == linkId
            from field in item.Fields
            select new { item.RecordedAt, item.Position, field.Field, field.After })
            .ToListAsync(cancellationToken);
        var fields = recorded
            .OrderBy(entry => entry.RecordedAt)
            .ThenBy(entry => entry.Position)
            .GroupBy(entry => entry.Field)
            .ToDictionary(group => group.Key, group => new RecordedValue(group.Last().After, group.Last().RecordedAt));
        return new EarlierRecord(fields, newest.Title is not null && createdStored ? newest.RecordedAt : null);
    }

    public async Task<int> TitleRetentionDaysAsync(CancellationToken cancellationToken) =>
        await _database.FlowDefaults.Where(defaults => defaults.Id == FlowDefaults.SingletonId).Select(defaults => (int?)defaults.TitleRetentionDays).FirstOrDefaultAsync(cancellationToken)
        ?? FlowDefaults.Initial().TitleRetentionDays;

    public void Add(Run run) => _database.Runs.Add(run);

    public void AddNode(RunNode node) => _database.RunNodes.Add(node);

    public void AddItem(RunItem item) => _database.RunItems.Add(item);
}

// What the earlier items of a link recorded: per field the value recorded last, and when. NewestTitleAt is when the
// newest write of the link (created, updated or recreated) was recorded, if it still holds its title and the link's
// creation is still stored: content was recorded and kept there and every value since the creation is known, so a title
// or location no stored item mentions was empty. A failed item holds a title but records no field, so it does not count.
internal sealed record EarlierRecord(IReadOnlyDictionary<RunItemFieldName, RecordedValue> Fields, DateTime? NewestTitleAt);

internal sealed record RecordedValue(string? Value, DateTime RecordedAt);

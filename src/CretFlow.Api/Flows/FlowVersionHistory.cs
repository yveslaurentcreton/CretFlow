using CretFlow.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Flows;

// The earlier versions of a flow (REQ-016), found unbounded in the review of S-020. They are read newest first in pages,
// and a flow keeps its 100 most recent ones: the save that keeps one more removes the oldest, in the same transaction.
// A run records only its version's number, so a run older than the oldest kept version names a definition that is no
// longer listed.
internal sealed class FlowVersionHistory(CretFlowDbContext database)
{
    public const int KeptVersions = 100;
    public const int DefaultPageSize = 50;
    public const int MaximumPageSize = 100;

    private readonly CretFlowDbContext _database = database;

    // The versions before the given one (all when null), newest first; Next is the value of "before" for the next page,
    // null on the last.
    public async Task<FlowVersionPage> PageAsync(Guid flowId, long? before, int limit, CancellationToken cancellationToken)
    {
        var query = _database.FlowVersions.AsNoTracking().Where(version => version.FlowId == flowId);
        if (before is { } below)
        {
            query = query.Where(version => version.Version < below);
        }

        var versions = await query.OrderByDescending(version => version.Version).Take(limit + 1).ToListAsync(cancellationToken);
        return versions.Count > limit
            ? new FlowVersionPage(versions[..limit], versions[limit - 1].Version)
            : new FlowVersionPage(versions, Next: null);
    }

    // Marks for removal every earlier version beyond the kept ones, given the newest earlier version, which the save
    // adds; the caller's save removes them.
    public async Task TrimAsync(Guid flowId, long newestEarlierVersion, CancellationToken cancellationToken)
    {
        var oldestKept = newestEarlierVersion - KeptVersions + 1;
        var beyond = await _database.FlowVersions.Where(version => version.FlowId == flowId && version.Version < oldestKept).ToListAsync(cancellationToken);
        _database.FlowVersions.RemoveRange(beyond);
    }
}

internal sealed record FlowVersionPage(IReadOnlyList<FlowVersion> Versions, long? Next);

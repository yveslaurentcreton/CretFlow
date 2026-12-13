using CretFlow.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Flows;

// The earlier versions of a flow (REQ-016), found unbounded in the review of S-020, read newest first in pages. No count
// limits them: S-028's retention removes an earlier version 180 days after the version that replaced it was saved, so
// that no stored run names a version that is gone.
internal sealed class FlowVersionHistory(CretFlowDbContext database)
{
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
}

internal sealed record FlowVersionPage(IReadOnlyList<FlowVersion> Versions, long? Next);

using CretFlow.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Flows;

internal sealed class FlowRepository(CretFlowDbContext database) : IFlowRepository
{
    private readonly CretFlowDbContext _database = database;

    public Task<Flow?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        _database.Flows.FirstOrDefaultAsync(flow => flow.Id == id, cancellationToken);

    public async Task<IReadOnlyList<FlowVersion>> ListVersionsAsync(Guid flowId, CancellationToken cancellationToken) =>
        await _database.FlowVersions.Where(version => version.FlowId == flowId).OrderBy(version => version.Version).ToListAsync(cancellationToken);

    public void Add(Flow flow) => _database.Flows.Add(flow);

    public void AddVersion(FlowVersion version) => _database.FlowVersions.Add(version);

    public void MarkChanged(Flow flow) => _database.Entry(flow).Property(entry => entry.Version).IsModified = true;
}

using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Flows;

// A connection is used by every flow whose definition names it on any node, whatever the flow's state: a flow being
// deleted still removes its mirrors through it. The connections are in the definitions, so the flows are read whole;
// an instance has a handful of them.
internal sealed class FlowConnectionUsage(CretFlowDbContext database) : IConnectionUsage
{
    private readonly CretFlowDbContext _database = database;

    public async Task<bool> IsUsedAsync(Guid connectionId, CancellationToken cancellationToken) =>
        (await ListUsersAsync([connectionId], cancellationToken)).ContainsKey(connectionId);

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<ConnectionUser>>> ListUsersAsync(IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken)
    {
        var wanted = connectionIds.ToHashSet();
        var flows = await _database.Flows.AsNoTracking()
            .Select(flow => new { flow.Id, flow.Name, flow.DefinitionJson })
            .ToListAsync(cancellationToken);
        var users = new Dictionary<Guid, List<ConnectionUser>>();
        foreach (var flow in flows.OrderBy(flow => flow.Name, StringComparer.OrdinalIgnoreCase).ThenBy(flow => flow.Id))
        {
            var used = FlowDefinition.FromJson(flow.DefinitionJson).Nodes
                .Select(node => node.ConnectionId)
                .OfType<Guid>()
                .Where(wanted.Contains)
                .Distinct();
            foreach (var connectionId in used)
            {
                if (!users.TryGetValue(connectionId, out var list))
                {
                    users[connectionId] = list = [];
                }

                list.Add(new ConnectionUser(flow.Id, flow.Name));
            }
        }

        return users.ToDictionary(pair => pair.Key, IReadOnlyList<ConnectionUser> (pair) => pair.Value);
    }
}

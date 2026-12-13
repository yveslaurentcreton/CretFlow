using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Api.Flows.Shape;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Flows;

// A connection is used by every flow whose definition names it on any node, whatever the flow's state: a flow being
// deleted still removes its mirrors through it. The connections are in the definitions, so the flows are read whole;
// an instance has a handful of them. Flows are named in the order of their names.
internal sealed class FlowConnectionUsage(CretFlowDbContext database, NodeTypeCatalogue catalogue) : IConnectionUsage
{
    private readonly CretFlowDbContext _database = database;
    private readonly NodeTypeCatalogue _catalogue = catalogue;

    public async Task<bool> IsUsedAsync(Guid connectionId, CancellationToken cancellationToken) =>
        (await ListUsersAsync([connectionId], cancellationToken)).ContainsKey(connectionId);

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<ConnectionUser>>> ListUsersAsync(IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken)
    {
        var wanted = connectionIds.ToHashSet();
        var users = new Dictionary<Guid, List<ConnectionUser>>();
        foreach (var flow in await ReadAsync(cancellationToken))
        {
            var used = flow.Definition.Nodes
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

                list.Add(flow.User);
            }
        }

        return users.ToDictionary(pair => pair.Key, IReadOnlyList<ConnectionUser> (pair) => pair.Value);
    }

    public async Task<ConnectionUser?> FindSourceReaderAsync(Guid connectionId, Guid? exceptFlowId, CancellationToken cancellationToken) =>
        (await ReadAsync(cancellationToken))
            .Where(flow => flow.User.Id != exceptFlowId && ReadsSource(flow.Definition, connectionId))
            .Select(flow => flow.User)
            .FirstOrDefault();

    public async Task<IReadOnlyList<ConnectionUser>> ListFullDetailReadersAsync(Guid connectionId, CancellationToken cancellationToken) =>
        [.. (await ReadAsync(cancellationToken))
            .Where(flow => ReadsSource(flow.Definition, connectionId) && NeedsFullDetail(flow.Definition))
            .Select(flow => flow.User)];

    // The trigger of the definition reads the connection.
    private bool ReadsSource(FlowDefinition definition, Guid connectionId) =>
        definition.Nodes.Any(node => node.ConnectionId == connectionId && _catalogue.Find(node.Type)?.Kind is NodeKind.Trigger);

    // As FlowDefinitionValidator's scope check: a shape at detail level "full" needs the event's body.
    private static bool NeedsFullDetail(FlowDefinition definition) =>
        definition.Nodes.Any(node => node.Type == CalendarShapeNodeType.TypeKey && CalendarShapeSettings.Read(node.Settings).DetailLevel is DetailLevel.Full);

    private async Task<List<StoredFlow>> ReadAsync(CancellationToken cancellationToken)
    {
        var flows = await _database.Flows.AsNoTracking()
            .Select(flow => new { flow.Id, flow.Name, flow.DefinitionJson })
            .ToListAsync(cancellationToken);
        return [.. flows
            .OrderBy(flow => flow.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(flow => flow.Id)
            .Select(flow => new StoredFlow(new ConnectionUser(flow.Id, flow.Name), FlowDefinition.FromJson(flow.DefinitionJson)))];
    }

    private sealed record StoredFlow(ConnectionUser User, FlowDefinition Definition);
}

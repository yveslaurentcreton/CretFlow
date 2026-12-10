using System.Globalization;
using CretFlow.Api.Connections;
using CretFlow.Api.Flows.Shape;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Microsoft365;

namespace CretFlow.Api.Flows;

// Checks a definition as a whole (REQ-016): a linear chain of one trigger, zero or more processors and one action, with
// no branch or cycle; known node types; each node's own settings and the flow's; every connection exists and has the
// provider its node needs. Only a definition without any such problem gets the scope check (REQ-007), which a
// re-authorization resolves rather than a change of the definition.
internal sealed class FlowDefinitionValidator(NodeTypeCatalogue catalogue, IConnectionRepository connections)
{
    private readonly NodeTypeCatalogue _catalogue = catalogue;
    private readonly IConnectionRepository _connections = connections;

    public async Task<FlowDefinitionValidation> ValidateAsync(FlowDefinition definition, CancellationToken cancellationToken)
    {
        var types = definition.Nodes.Select(node => _catalogue.Find(node.Type)).ToList();
        var problems = new List<FlowDefinitionProblem>();
        CheckNodes(definition, types, problems);
        CheckGraph(definition, types, problems);
        problems.AddRange(FlowSettings.Declaration.Validate(definition.Settings).Select(problem =>
            new FlowDefinitionProblem(Join("settings", problem.Field), problem.Code, Prefix("The flow's settings", problem), NodeId: null)));
        var nodeConnections = await CheckConnectionsAsync(definition, types, problems, cancellationToken);
        if (problems.Count > 0)
        {
            return new FlowDefinitionValidation.Invalid(problems);
        }

        return CheckScopes(definition, types, nodeConnections);
    }

    private static void CheckNodes(FlowDefinition definition, List<INodeType?> types, List<FlowDefinitionProblem> problems)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < definition.Nodes.Count; i++)
        {
            var node = definition.Nodes[i];
            if (!seen.Add(node.Id))
            {
                problems.Add(new($"nodes[{i}].id", FlowDefinitionProblemCodes.DuplicateNodeId, $"Another node has the id {node.Id}.", node.Id));
            }

            if (types[i] is not { } type)
            {
                problems.Add(new($"nodes[{i}].type", FlowDefinitionProblemCodes.UnknownType, $"Node {node.Id} has a type that CretFlow does not know.", node.Id));
                continue;
            }

            problems.AddRange(type.Validate(node.Settings).Select(problem =>
                new FlowDefinitionProblem(Join($"nodes[{i}].settings", problem.Field), problem.Code, Prefix($"Node {node.Id}", problem), node.Id)));
        }
    }

    private static void CheckGraph(FlowDefinition definition, List<INodeType?> types, List<FlowDefinitionProblem> problems)
    {
        var indexById = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < definition.Nodes.Count; i++)
        {
            indexById.TryAdd(definition.Nodes[i].Id, i);
        }

        var next = definition.Nodes.Select(_ => new List<int>()).ToList();
        var incoming = new int[definition.Nodes.Count];
        var graphProblems = problems.Count;
        for (var i = 0; i < definition.Edges.Count; i++)
        {
            var edge = definition.Edges[i];
            var hasFrom = indexById.TryGetValue(edge.From, out var from);
            var hasTo = indexById.TryGetValue(edge.To, out var to);
            if (!hasFrom)
            {
                problems.Add(new($"edges[{i}].from", FlowDefinitionProblemCodes.UnknownNode, $"Edge {i + 1} starts at a node that does not exist.", null));
            }

            if (!hasTo)
            {
                problems.Add(new($"edges[{i}].to", FlowDefinitionProblemCodes.UnknownNode, $"Edge {i + 1} ends at a node that does not exist.", null));
            }

            if (hasFrom && hasTo)
            {
                next[from].Add(to);
                incoming[to]++;
            }
        }

        for (var i = 0; i < definition.Nodes.Count; i++)
        {
            var id = definition.Nodes[i].Id;
            if (next[i].Count > 1)
            {
                problems.Add(new($"nodes[{i}]", FlowDefinitionProblemCodes.Branch, $"Node {id} leads to more than one node; a flow is one chain.", id));
            }

            if (incoming[i] > 1)
            {
                problems.Add(new($"nodes[{i}]", FlowDefinitionProblemCodes.Branch, $"More than one node leads to node {id}; a flow is one chain.", id));
            }
        }

        if (HasCycle(next, incoming))
        {
            problems.Add(new("edges", FlowDefinitionProblemCodes.Cycle, "The edges form a cycle; a flow is one chain from the trigger to the action.", null));
        }

        // A repeated id, an unknown type, an unknown node, a branch or a cycle already says what is wrong with the chain.
        if (problems.Count > graphProblems || indexById.Count < definition.Nodes.Count || types.Any(type => type is null))
        {
            return;
        }

        CheckChain(definition, types, next, incoming, problems);
    }

    // Kahn's algorithm: a node is taken once nothing leads to it any more; what remains lies on a cycle.
    private static bool HasCycle(List<List<int>> next, int[] incoming)
    {
        var remaining = (int[])incoming.Clone();
        var ready = new Queue<int>(Enumerable.Range(0, remaining.Length).Where(i => remaining[i] == 0));
        var taken = 0;
        while (ready.TryDequeue(out var node))
        {
            taken++;
            foreach (var target in next[node].Where(target => --remaining[target] == 0))
            {
                ready.Enqueue(target);
            }
        }

        return taken < remaining.Length;
    }

    private static void CheckChain(FlowDefinition definition, List<INodeType?> types, List<List<int>> next, int[] incoming, List<FlowDefinitionProblem> problems)
    {
        var triggers = Enumerable.Range(0, types.Count).Where(i => types[i]!.Kind is NodeKind.Trigger).ToList();
        var actions = types.Count(type => type!.Kind is NodeKind.Action);
        if (triggers.Count != 1)
        {
            problems.Add(new("nodes", FlowDefinitionProblemCodes.TriggerCount, string.Create(CultureInfo.InvariantCulture, $"A flow has exactly one trigger; this one has {triggers.Count}."), null));
        }

        if (actions != 1)
        {
            problems.Add(new("nodes", FlowDefinitionProblemCodes.ActionCount, string.Create(CultureInfo.InvariantCulture, $"A flow has exactly one action; this one has {actions}."), null));
        }

        if (triggers.Count != 1 || actions != 1)
        {
            return;
        }

        var chain = new List<int> { triggers[0] };
        while (next[chain[^1]] is [var following])
        {
            chain.Add(following);
        }

        var kinds = chain.Select(i => types[i]!.Kind).ToList();
        var isChain = chain.Count == definition.Nodes.Count
            && incoming[triggers[0]] == 0
            && kinds[^1] is NodeKind.Action
            && kinds.Skip(1).SkipLast(1).All(kind => kind is NodeKind.Processor);
        if (!isChain)
        {
            problems.Add(new("edges", FlowDefinitionProblemCodes.NotAChain, "The edges join every node into one chain: the trigger, then the processors, then the action.", null));
        }
    }

    private async Task<Dictionary<int, Connection>> CheckConnectionsAsync(
        FlowDefinition definition,
        List<INodeType?> types,
        List<FlowDefinitionProblem> problems,
        CancellationToken cancellationToken)
    {
        var found = new Dictionary<int, Connection>();
        for (var i = 0; i < definition.Nodes.Count; i++)
        {
            var node = definition.Nodes[i];
            if (types[i] is not { } type)
            {
                continue;
            }

            var field = $"nodes[{i}].connectionId";
            if (type.ConnectionProvider is null)
            {
                if (node.ConnectionId is not null)
                {
                    problems.Add(new(field, FlowDefinitionProblemCodes.ConnectionNotAllowed, $"Node {node.Id} uses no connection.", node.Id));
                }

                continue;
            }

            if (node.ConnectionId is not { } connectionId)
            {
                problems.Add(new(field, FlowDefinitionProblemCodes.ConnectionRequired, $"Node {node.Id} needs a connection to {type.ConnectionProvider}.", node.Id));
                continue;
            }

            var connection = await _connections.FindAsync(connectionId, cancellationToken);
            if (connection is null)
            {
                problems.Add(new(field, FlowDefinitionProblemCodes.UnknownConnection, $"The connection of node {node.Id} does not exist.", node.Id));
            }
            else if (connection.Provider != type.ConnectionProvider)
            {
                problems.Add(new(field, FlowDefinitionProblemCodes.WrongProvider, $"Node {node.Id} needs a connection to {type.ConnectionProvider}, not to {connection.Provider}.", node.Id));
            }
            else
            {
                found[i] = connection;
            }
        }

        return found;
    }

    // REQ-007: detail level "full" on any processor needs Calendars.Read on the trigger's Microsoft 365 connection;
    // otherwise Calendars.ReadBasic or Calendars.Read will do. Scopes are compared as the Microsoft 365 profile reads
    // them, with or without the Graph address.
    private static FlowDefinitionValidation CheckScopes(FlowDefinition definition, List<INodeType?> types, Dictionary<int, Connection> nodeConnections)
    {
        var trigger = Enumerable.Range(0, types.Count).Single(i => types[i]!.Kind is NodeKind.Trigger);
        if (types[trigger]!.ConnectionProvider != ProviderKeys.Microsoft365)
        {
            return new FlowDefinitionValidation.Valid();
        }

        var connection = nodeConnections[trigger];
        var needsFullDetail = definition.Nodes.Any(node =>
            node.Type == CalendarShapeNodeType.TypeKey && CalendarShapeSettings.Read(node.Settings).DetailLevel is DetailLevel.Full);
        IReadOnlyList<string> sufficient = needsFullDetail
            ? [Microsoft365Scopes.CalendarsRead]
            : [Microsoft365Scopes.CalendarsReadBasic, Microsoft365Scopes.CalendarsRead];
        var holds = sufficient.Any(scope => connection.GrantedScopes.Any(granted => Microsoft365Scopes.AreSame(granted, scope)));
        return holds
            ? new FlowDefinitionValidation.Valid()
            : new FlowDefinitionValidation.ReauthorizationRequired(connection.Id, [sufficient[0]]);
    }

    private static string Join(string path, string field) => field.Length == 0 ? path : $"{path}.{field}";

    private static string Prefix(string subject, NodeSettingsProblem problem) => $"{subject}: {problem.Message}";
}

internal abstract record FlowDefinitionValidation
{
    private FlowDefinitionValidation()
    {
    }

    public sealed record Valid : FlowDefinitionValidation;

    public sealed record Invalid(IReadOnlyList<FlowDefinitionProblem> Problems) : FlowDefinitionValidation;

    // The definition is valid, but the connection must be authorized again for these scopes, in the form the
    // authorization requests them.
    public sealed record ReauthorizationRequired(Guid ConnectionId, IReadOnlyList<string> Scopes) : FlowDefinitionValidation;
}

// Field is the path inside the definition, such as "nodes[0].settings.daysAhead"; NodeId names the node it concerns.
internal sealed record FlowDefinitionProblem(string Field, string Code, string Message, string? NodeId);

internal static class FlowDefinitionProblemCodes
{
    public const string DuplicateNodeId = "duplicateNodeId";
    public const string UnknownType = "unknownType";
    public const string UnknownNode = "unknownNode";
    public const string Branch = "branch";
    public const string Cycle = "cycle";
    public const string TriggerCount = "triggerCount";
    public const string ActionCount = "actionCount";
    public const string NotAChain = "notAChain";
    public const string ConnectionRequired = "connectionRequired";
    public const string ConnectionNotAllowed = "connectionNotAllowed";
    public const string UnknownConnection = "unknownConnection";
    public const string WrongProvider = "wrongProvider";
}

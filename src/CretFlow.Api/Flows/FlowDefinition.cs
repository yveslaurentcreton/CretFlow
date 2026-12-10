using System.Text.Json;

namespace CretFlow.Api.Flows;

// A flow's definition as stored and as the API carries it:
// { "nodes": [{ "id", "type", "connectionId", "settings", "position": { "x", "y" } }], "edges": [{ "from", "to" }],
//   "settings": { "guard": { "minimum", "percent" } } }.
internal sealed record FlowDefinition(IReadOnlyList<FlowNode> Nodes, IReadOnlyList<FlowEdge> Edges, JsonElement Settings)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static FlowDefinition FromJson(string json) =>
        JsonSerializer.Deserialize<FlowDefinition>(json, JsonOptions) ?? throw new JsonException("A stored flow definition is null.");

    // Everything but the nodes' positions, which the canvas changes without changing what the flow does (REQ-016).
    public bool ContentEquals(FlowDefinition other) =>
        Nodes.Count == other.Nodes.Count
        && Nodes.Zip(other.Nodes).All(pair => pair.First.ContentEquals(pair.Second))
        && Edges.SequenceEqual(other.Edges)
        && JsonElement.DeepEquals(Settings, other.Settings);
}

internal sealed record FlowNode(string Id, string Type, Guid? ConnectionId, JsonElement Settings, NodePosition Position)
{
    public bool ContentEquals(FlowNode other) =>
        Id == other.Id
        && Type == other.Type
        && ConnectionId == other.ConnectionId
        && JsonElement.DeepEquals(Settings, other.Settings);
}

internal sealed record NodePosition(double X, double Y);

internal sealed record FlowEdge(string From, string To);

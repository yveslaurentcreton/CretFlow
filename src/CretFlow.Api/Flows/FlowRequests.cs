using System.Text.Json;

namespace CretFlow.Api.Flows;

// Name, when given, renames the flow in the same save (S-054); without it the name stays as it is.
internal sealed record SaveFlowDefinitionRequest(SaveFlowDefinitionRequest.DefinitionBody? Definition, long? ExpectedVersion, string? Name = null)
{
    public sealed record DefinitionBody(IReadOnlyList<NodeBody>? Nodes, IReadOnlyList<EdgeBody>? Edges, JsonElement Settings);

    public sealed record NodeBody(string? Id, string? Type, Guid? ConnectionId, JsonElement Settings, PositionBody? Position);

    public sealed record PositionBody(double? X, double? Y);

    public sealed record EdgeBody(string? From, string? To);

    // Only for a request that passed SaveFlowDefinitionRequestValidator.
    public FlowDefinition ToDefinition()
    {
        var definition = Definition!;
        return new FlowDefinition(
            [.. definition.Nodes!.Select(node => new FlowNode(node.Id!, node.Type!, node.ConnectionId, node.Settings, new NodePosition(node.Position!.X!.Value, node.Position.Y!.Value)))],
            [.. definition.Edges!.Select(edge => new FlowEdge(edge.From!, edge.To!))],
            definition.Settings);
    }
}

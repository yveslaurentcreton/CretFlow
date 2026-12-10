using System.Collections.Frozen;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Flows;

// The node types the connectors and the Flows part registered, by key. Two types with one key stop the first use. The
// run executor finds a node's behaviour here too: the same object is an ITriggerNode, IProcessorNode or IActionNode.
internal sealed class NodeTypeCatalogue(IEnumerable<INodeType> nodeTypes)
{
    private readonly FrozenDictionary<string, INodeType> _byKey = nodeTypes.ToFrozenDictionary(type => type.Key, StringComparer.Ordinal);

    // Triggers, processors, actions; by key within each kind.
    public IReadOnlyList<INodeType> All => [.. _byKey.Values.OrderBy(type => type.Kind).ThenBy(type => type.Key, StringComparer.Ordinal)];

    public INodeType? Find(string key) => _byKey.GetValueOrDefault(key);
}

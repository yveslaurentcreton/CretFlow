namespace CretFlow.Api.Flows;

// An earlier definition of a flow, kept for reference when a later one replaced it (REQ-016). SavedAt is when this
// version was saved.
internal sealed class FlowVersion
{
    public FlowVersion(Guid flowId, long version, DateTime savedAt, string definitionJson)
    {
        FlowId = flowId;
        Version = version;
        SavedAt = savedAt;
        DefinitionJson = definitionJson;
    }

    public Guid FlowId { get; private set; }

    public long Version { get; private set; }

    public DateTime SavedAt { get; private set; }

    public string DefinitionJson { get; private set; }
}

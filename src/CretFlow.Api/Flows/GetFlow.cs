namespace CretFlow.Api.Flows;

// One flow for its page (S-054): the stored flow with the fields its entry in the flows list has, from the same read
// model, and whether its connections are fixed because it has mirrors.
internal sealed class GetFlow(ListFlows listFlows, FlowMirrors mirrors)
{
    private readonly ListFlows _listFlows = listFlows;
    private readonly FlowMirrors _mirrors = mirrors;

    public async Task<FlowDetails?> ExecuteAsync(Guid id, CancellationToken cancellationToken) =>
        await _listFlows.FindAsync(id, cancellationToken) is { } item
            ? new FlowDetails(item, await _mirrors.AnyAsync(id, cancellationToken))
            : null;
}

internal sealed record FlowDetails(FlowListItem Item, bool ConnectionsFixed)
{
    public Flow Flow => Item.Flow;
}

internal sealed class ListFlowVersions(IFlowRepository flows, FlowVersionHistory history)
{
    private readonly IFlowRepository _flows = flows;
    private readonly FlowVersionHistory _history = history;

    // One page of the earlier versions, newest first; null when the flow does not exist.
    public async Task<FlowVersionPage?> ExecuteAsync(Guid id, long? before, int limit, CancellationToken cancellationToken) =>
        await _flows.FindAsync(id, cancellationToken) is null ? null : await _history.PageAsync(id, before, limit, cancellationToken);
}

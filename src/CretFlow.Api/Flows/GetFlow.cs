namespace CretFlow.Api.Flows;

internal sealed class GetFlow(IFlowRepository flows)
{
    private readonly IFlowRepository _flows = flows;

    public Task<Flow?> ExecuteAsync(Guid id, CancellationToken cancellationToken) => _flows.FindAsync(id, cancellationToken);
}

internal sealed class ListFlowVersions(IFlowRepository flows, FlowVersionHistory history)
{
    private readonly IFlowRepository _flows = flows;
    private readonly FlowVersionHistory _history = history;

    // One page of the earlier versions, newest first; null when the flow does not exist.
    public async Task<FlowVersionPage?> ExecuteAsync(Guid id, long? before, int limit, CancellationToken cancellationToken) =>
        await _flows.FindAsync(id, cancellationToken) is null ? null : await _history.PageAsync(id, before, limit, cancellationToken);
}

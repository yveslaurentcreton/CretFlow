namespace CretFlow.Api.Flows;

internal sealed class GetFlow(IFlowRepository flows)
{
    private readonly IFlowRepository _flows = flows;

    public Task<Flow?> ExecuteAsync(Guid id, CancellationToken cancellationToken) => _flows.FindAsync(id, cancellationToken);
}

internal sealed class ListFlowVersions(IFlowRepository flows)
{
    private readonly IFlowRepository _flows = flows;

    // Null when the flow does not exist.
    public async Task<IReadOnlyList<FlowVersion>?> ExecuteAsync(Guid id, CancellationToken cancellationToken) =>
        await _flows.FindAsync(id, cancellationToken) is null ? null : await _flows.ListVersionsAsync(id, cancellationToken);
}

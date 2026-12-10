namespace CretFlow.Api.Flows;

internal interface IFlowRepository
{
    Task<Flow?> FindAsync(Guid id, CancellationToken cancellationToken);

    // The earlier versions of a flow, oldest first.
    Task<IReadOnlyList<FlowVersion>> ListVersionsAsync(Guid flowId, CancellationToken cancellationToken);

    void Add(Flow flow);

    void AddVersion(FlowVersion version);
}

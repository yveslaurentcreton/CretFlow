namespace CretFlow.Api.Flows;

internal interface IFlowRepository
{
    Task<Flow?> FindAsync(Guid id, CancellationToken cancellationToken);

    // The earlier versions of a flow, oldest first.
    Task<IReadOnlyList<FlowVersion>> ListVersionsAsync(Guid flowId, CancellationToken cancellationToken);

    void Add(Flow flow);

    void AddVersion(FlowVersion version);

    // Saves the flow under its version check although nothing of it changed, for a change that depends on what the
    // flow's runs write beside it, such as the marks of its held links (S-055): a save since the flow was read then
    // makes this one lose.
    void MarkChanged(Flow flow);
}

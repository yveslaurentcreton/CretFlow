namespace CretFlow.Api.Connections;

internal sealed class ListConnections(IConnectionRepository connections)
{
    private readonly IConnectionRepository _connections = connections;

    public Task<IReadOnlyList<Connection>> ExecuteAsync(CancellationToken cancellationToken) => _connections.ListAsync(cancellationToken);
}

internal sealed class GetConnection(IConnectionRepository connections)
{
    private readonly IConnectionRepository _connections = connections;

    public Task<Connection?> ExecuteAsync(Guid id, CancellationToken cancellationToken) => _connections.FindAsync(id, cancellationToken);
}

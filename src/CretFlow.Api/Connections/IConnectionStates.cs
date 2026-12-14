namespace CretFlow.Api.Connections;

// The states of connections, for the parts that wait for a connection without knowing the connection itself: the flows
// paused for a connection's re-authorization are resumed once it is connected again (S-046). The Connections part
// still knows nothing of flows.
internal interface IConnectionStates
{
    // By connection id; a connection that does not exist has no entry.
    Task<IReadOnlyDictionary<Guid, ConnectionState>> GetStatesAsync(IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken);
}

internal sealed class ConnectionStates(IConnectionRepository connections) : IConnectionStates
{
    private readonly IConnectionRepository _connections = connections;

    public async Task<IReadOnlyDictionary<Guid, ConnectionState>> GetStatesAsync(IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken)
    {
        if (connectionIds.Count == 0)
        {
            return new Dictionary<Guid, ConnectionState>();
        }

        return (await _connections.ListAsync(cancellationToken))
            .Where(connection => connectionIds.Contains(connection.Id))
            .ToDictionary(connection => connection.Id, connection => connection.State);
    }
}

namespace CretFlow.Api.Connections;

// Which flows use a connection: a connection in use is not removed, and the connections list shows its users. The
// flows answer here (FlowConnectionUsage).
internal interface IConnectionUsage
{
    Task<bool> IsUsedAsync(Guid connectionId, CancellationToken cancellationToken);

    // The flows that use each of the connections, by name; a connection that no flow uses has no entry.
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<ConnectionUser>>> ListUsersAsync(IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken);

    // The flow other than the given one whose trigger reads the connection, if any: one source connection feeds one
    // flow (REQ-015).
    Task<ConnectionUser?> FindSourceReaderAsync(Guid connectionId, Guid? exceptFlowId, CancellationToken cancellationToken);

    // The flows whose trigger reads the connection at detail level "full", which needs Calendars.Read (REQ-007).
    Task<IReadOnlyList<ConnectionUser>> ListFullDetailReadersAsync(Guid connectionId, CancellationToken cancellationToken);
}

// A flow that uses a connection.
internal sealed record ConnectionUser(Guid Id, string Name);

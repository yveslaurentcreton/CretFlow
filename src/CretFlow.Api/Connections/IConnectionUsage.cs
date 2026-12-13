namespace CretFlow.Api.Connections;

// Which flows use a connection: a connection in use is not removed, and the connections list shows its users. The
// flows answer here (FlowConnectionUsage).
internal interface IConnectionUsage
{
    Task<bool> IsUsedAsync(Guid connectionId, CancellationToken cancellationToken);

    // The flows that use each of the connections, by name; a connection that no flow uses has no entry.
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<ConnectionUser>>> ListUsersAsync(IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken);
}

// A flow that uses a connection.
internal sealed record ConnectionUser(Guid Id, string Name);

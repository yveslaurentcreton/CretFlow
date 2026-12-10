namespace CretFlow.Api.Connections;

internal interface IConnectionRepository
{
    Task<IReadOnlyList<Connection>> ListAsync(CancellationToken cancellationToken);

    Task<Connection?> FindAsync(Guid id, CancellationToken cancellationToken);

    // Ignoring case, as the label rule does.
    Task<Connection?> FindByLabelAsync(string label, CancellationToken cancellationToken);

    // Backs the rule that one account cannot be added twice through the same app registration.
    Task<Connection?> FindByAccountAsync(string provider, string clientId, string accountKey, CancellationToken cancellationToken);

    void Add(Connection connection);

    // Saves the connection under its version check although nothing of it changed, for a change that depends on what
    // was read of it: the save then loses to another writer that changed it since.
    void MarkChanged(Connection connection);

    // Removes the connection with its calendars and pending authorizations.
    void Remove(Connection connection);
}

internal interface IPendingAuthorizationRepository
{
    // By the plain state value of the redirect; only its hash is stored.
    Task<PendingAuthorization?> FindByStateAsync(string state, CancellationToken cancellationToken);

    Task<PendingAuthorization?> FindAsync(Guid id, CancellationToken cancellationToken);

    // The latest authorization of the connection that this browser started, by the plain value of its binding cookie.
    Task<PendingAuthorization?> FindStartedByBrowserAsync(Guid connectionId, string browserBinding, CancellationToken cancellationToken);

    Task<IReadOnlyList<PendingAuthorization>> ListCreatedUpToAsync(DateTime createdUpTo, CancellationToken cancellationToken);

    void Add(PendingAuthorization pendingAuthorization);

    void Remove(PendingAuthorization pendingAuthorization);
}

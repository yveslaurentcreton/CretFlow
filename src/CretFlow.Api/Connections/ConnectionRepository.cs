using CretFlow.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Connections;

internal sealed class ConnectionRepository(CretFlowDbContext database) : IConnectionRepository
{
    private readonly CretFlowDbContext _database = database;

    public async Task<IReadOnlyList<Connection>> ListAsync(CancellationToken cancellationToken) =>
        await _database.Connections.OrderBy(connection => connection.NormalizedLabel).ToListAsync(cancellationToken);

    public Task<Connection?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        _database.Connections.FirstOrDefaultAsync(connection => connection.Id == id, cancellationToken);

    public Task<Connection?> FindByLabelAsync(string label, CancellationToken cancellationToken)
    {
        var normalizedLabel = Connection.NormalizeLabel(label);
        return _database.Connections.FirstOrDefaultAsync(connection => connection.NormalizedLabel == normalizedLabel, cancellationToken);
    }

    public Task<Connection?> FindByAccountAsync(string provider, string clientId, string accountKey, CancellationToken cancellationToken) =>
        _database.Connections.FirstOrDefaultAsync(
            connection => connection.Provider == provider && connection.ClientId == clientId && connection.AccountKey == accountKey,
            cancellationToken);

    public void Add(Connection connection) => _database.Connections.Add(connection);

    public void Remove(Connection connection) => _database.Connections.Remove(connection);

    public void MarkChanged(Connection connection) => _database.Entry(connection).Property(entry => entry.Version).IsModified = true;
}

internal sealed class PendingAuthorizationRepository(CretFlowDbContext database) : IPendingAuthorizationRepository
{
    private readonly CretFlowDbContext _database = database;

    public Task<PendingAuthorization?> FindByStateAsync(string state, CancellationToken cancellationToken)
    {
        var stateHash = PendingAuthorization.Hash(state);
        return _database.PendingAuthorizations.FirstOrDefaultAsync(pending => pending.StateHash == stateHash, cancellationToken);
    }

    public Task<PendingAuthorization?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        _database.PendingAuthorizations.FirstOrDefaultAsync(pending => pending.Id == id, cancellationToken);

    public Task<PendingAuthorization?> FindStartedByBrowserAsync(Guid connectionId, string browserBinding, CancellationToken cancellationToken)
    {
        var browserBindingHash = PendingAuthorization.Hash(browserBinding);
        return _database.PendingAuthorizations
            .Where(pending => pending.ConnectionId == connectionId && pending.BrowserBindingHash == browserBindingHash)
            .OrderByDescending(pending => pending.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PendingAuthorization>> ListCreatedUpToAsync(DateTime createdUpTo, CancellationToken cancellationToken) =>
        await _database.PendingAuthorizations.Where(pending => pending.CreatedAt <= createdUpTo).ToListAsync(cancellationToken);

    public void Add(PendingAuthorization pendingAuthorization) => _database.PendingAuthorizations.Add(pendingAuthorization);

    public void Remove(PendingAuthorization pendingAuthorization) => _database.PendingAuthorizations.Remove(pendingAuthorization);
}

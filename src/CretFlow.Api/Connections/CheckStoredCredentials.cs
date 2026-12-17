using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Connections;

// A connected connection whose stored values the key ring cannot decrypt needs re-authorization for missing keys, and
// one set aside for missing keys whose values decrypt again is connected again; its attention item is raised or
// resolved in the same save. Stored values are never deleted or
// overwritten, so a wrong mount on one start does not cost the owner their authorizations. The access token in memory of
// a connection set aside is revoked with the save. A save that loses to another writer of a connection is checked once
// more on fresh data; a second loss is left to the next check.
internal sealed partial class CheckStoredCredentials(
    IConnectionRepository connections,
    IUnitOfWork unitOfWork,
    ICredentialProtector protector,
    AccessTokenCache accessTokens,
    ConnectionAttention attention,
    TimeProvider timeProvider,
    ILogger<CheckStoredCredentials> logger)
{
    private readonly IConnectionRepository _connections = connections;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly ICredentialProtector _protector = protector;
    private readonly AccessTokenCache _accessTokens = accessTokens;
    private readonly ConnectionAttention _attention = attention;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<CheckStoredCredentials> _logger = logger;

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        try
        {
            await CheckAsync(cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
            await CheckAsync(cancellationToken);
        }
    }

    private async Task CheckAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var setAside = new List<Connection>();
        var restored = new List<Connection>();
        foreach (var connection in await _connections.ListAsync(cancellationToken))
        {
            if (connection.State is ConnectionState.Connected && !Decrypts(connection))
            {
                connection.RequireReauthorization(ReauthorizationReason.KeysMissing, providerCode: null);
                await _attention.NeedsReauthorizationAsync(connection, failure: null, now, cancellationToken);
                _accessTokens.Forget(connection.Id);
                setAside.Add(connection);
            }
            else if (connection is { State: ConnectionState.ReauthorizationRequired, Reason: ReauthorizationReason.KeysMissing } && Decrypts(connection))
            {
                connection.RestoreAfterKeysReturned();
                await _attention.ConnectedAsync(connection, now, cancellationToken);
                restored.Add(connection);
            }
        }

        if (setAside.Count == 0 && restored.Count == 0)
        {
            return;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        foreach (var connection in setAside)
        {
            _accessTokens.Revoke(connection.Id, connection.Version);
            LogKeysMissing(_logger, connection.Id);
        }

        foreach (var connection in restored)
        {
            LogKeysReturned(_logger, connection.Id);
        }
    }

    private bool Decrypts(Connection connection) =>
        Decrypts(CredentialKind.RefreshToken, connection.RefreshToken) && Decrypts(CredentialKind.ClientSecret, connection.ClientSecret);

    private bool Decrypts(CredentialKind kind, ProtectedCredential? value) =>
        value is not { } stored || _protector.Unprotect(kind, stored) is CredentialUnprotection.Unprotected;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection {ConnectionId} needs re-authorization: the key ring cannot decrypt its stored credentials. They are kept; start CretFlow with the key ring that belongs to this database to use them again.")]
    private static partial void LogKeysMissing(ILogger logger, Guid connectionId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connection {ConnectionId} is connected again: the key ring decrypts its stored credentials")]
    private static partial void LogKeysReturned(ILogger logger, Guid connectionId);
}

// Changes connections only while this instance holds the instance lease, so a second instance started by mistake on
// the same data directory with another key ring cannot set the running instance's connections aside. The lease service
// is registered before this one and takes the lease in its start, so when this instance holds it at start the check
// runs before the application takes requests and readiness follows it. Otherwise it runs on the first tick on which
// the lease is held, and again each time the lease is held after a tick without it. A failed check is logged and tried
// again at the next tick; it never ends the start or the service.
internal sealed partial class StoredCredentialsCheck(
    IServiceScopeFactory scopes,
    InstanceLeaseHolder lease,
    TimeProvider timeProvider,
    ILogger<StoredCredentialsCheck> logger) : PeriodicBackgroundService(InstanceLeaseHolder.RenewalInterval, timeProvider)
{
    private readonly IServiceScopeFactory _scopes = scopes;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly ILogger<StoredCredentialsCheck> _logger = logger;
    private bool _checkedWhileHeld;

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await CheckIfLeaseHeldAsync(cancellationToken);
        if (!_checkedWhileHeld && !_lease.IsHeld)
        {
            LogWaitingForLease(_logger);
        }

        await base.StartAsync(cancellationToken);
    }

    protected override Task OnTickAsync(CancellationToken stoppingToken) => CheckIfLeaseHeldAsync(stoppingToken);

    private async Task CheckIfLeaseHeldAsync(CancellationToken cancellationToken)
    {
        if (!_lease.IsHeld)
        {
            _checkedWhileHeld = false;
            return;
        }

        if (_checkedWhileHeld)
        {
            return;
        }

        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<CheckStoredCredentials>().ExecuteAsync(cancellationToken);
            _checkedWhileHeld = true;
        }
        catch (Exception exception) when (exception is SqliteException or DbUpdateException or ConcurrentUpdateException)
        {
            LogCheckFailed(_logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The stored credentials are checked once this instance holds the instance lease")]
    private static partial void LogWaitingForLease(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The stored credentials could not be checked; the check is tried again shortly")]
    private static partial void LogCheckFailed(ILogger logger, Exception exception);
}

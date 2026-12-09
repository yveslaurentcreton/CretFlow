using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Api.Connections;

// At every start: a connected connection whose stored values the key ring cannot decrypt needs re-authorization for
// missing keys, and one set aside for missing keys whose values decrypt again is connected again. Stored values are
// never deleted or overwritten, so a wrong mount on one start does not cost the owner his authorizations.
internal sealed partial class CheckStoredCredentials(
    IConnectionRepository connections,
    IUnitOfWork unitOfWork,
    ICredentialProtector protector,
    ILogger<CheckStoredCredentials> logger)
{
    private readonly IConnectionRepository _connections = connections;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly ICredentialProtector _protector = protector;
    private readonly ILogger<CheckStoredCredentials> _logger = logger;

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        var changed = false;
        foreach (var connection in await _connections.ListAsync(cancellationToken))
        {
            changed |= Check(connection);
        }

        if (changed)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
    }

    private bool Check(Connection connection)
    {
        if (connection.State is ConnectionState.Connected && !Decrypts(connection))
        {
            connection.RequireReauthorization(ReauthorizationReason.KeysMissing, providerCode: null);
            LogKeysMissing(_logger, connection.Id);
            return true;
        }

        if (connection is { State: ConnectionState.ReauthorizationRequired, Reason: ReauthorizationReason.KeysMissing } && Decrypts(connection))
        {
            connection.RestoreAfterKeysReturned();
            LogKeysReturned(_logger, connection.Id);
            return true;
        }

        return false;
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

// Runs after the database start and before the application takes requests, so readiness follows the check.
internal sealed class StoredCredentialsCheck(IServiceScopeFactory scopes) : IHostedService
{
    private readonly IServiceScopeFactory _scopes = scopes;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CheckStoredCredentials>().ExecuteAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

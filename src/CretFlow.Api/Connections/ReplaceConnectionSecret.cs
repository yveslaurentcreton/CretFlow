using CretFlow.Api.Data;

namespace CretFlow.Api.Connections;

// The secret is write-only: it is replaced here and never read back. The secret's expiry item is raised or resolved in
// the same save (REQ-012). A save that loses to another writer of the connection answers Conflict without a second try:
// the secret was meant for the app details the owner saw, and a re-authorization may have changed them. A connection
// rejected for its client then gets one refresh at once, which connects it again or keeps it set aside with the
// provider's new code (S-015); it runs on the application's lifetime, so a closed request does not cut off a refresh
// whose answer may rotate the refresh token. Any other connection keeps its state.
internal sealed partial class ReplaceConnectionSecret(
    IConnectionRepository connections,
    IUnitOfWork unitOfWork,
    ICredentialProtector protector,
    ConnectionAttention attention,
    RefreshAccessToken refreshAccessToken,
    AccessTokenCache accessTokens,
    IHostApplicationLifetime lifetime,
    TimeProvider timeProvider,
    ILogger<ReplaceConnectionSecret> logger)
{
    private readonly IConnectionRepository _connections = connections;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly ICredentialProtector _protector = protector;
    private readonly ConnectionAttention _attention = attention;
    private readonly RefreshAccessToken _refreshAccessToken = refreshAccessToken;
    private readonly AccessTokenCache _accessTokens = accessTokens;
    private readonly IHostApplicationLifetime _lifetime = lifetime;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<ReplaceConnectionSecret> _logger = logger;

    public async Task<ReplaceConnectionSecretOutcome> ExecuteAsync(Guid id, ReplaceConnectionSecretRequest request, CancellationToken cancellationToken)
    {
        var connection = await _connections.FindAsync(id, cancellationToken);
        if (connection is null)
        {
            return new ReplaceConnectionSecretOutcome.NotFound();
        }

        var secret = _protector.Protect(CredentialKind.ClientSecret, request.Secret!.Trim());
        var replacement = connection.ReplaceSecret(secret, request.SecretExpiresOn);
        if (replacement is SecretReplacement.Refused refused)
        {
            return new ReplaceConnectionSecretOutcome.Refused(new[] { refused.Check.ToError()! }.ByField());
        }

        await _attention.CheckSecretAsync(connection, _timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
            return new ReplaceConnectionSecretOutcome.Conflict();
        }

        LogReplaced(_logger, id);
        if (connection.AwaitsRefreshAfterSecretReplaced)
        {
            await RefreshAsync(connection);
        }

        return new ReplaceConnectionSecretOutcome.Replaced();
    }

    // The outcome is the connection's state, which the owner reads back; the refresh logs what it learned.
    private async Task RefreshAsync(Connection connection)
    {
        try
        {
            if (await _refreshAccessToken.RefreshAfterSecretReplacedAsync(connection, _lifetime.ApplicationStopping) is TokenRefreshOutcome.Refreshed refreshed)
            {
                _accessTokens.Remember(connection.Id, refreshed.Token, refreshed.ConnectionVersion);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !_lifetime.ApplicationStopping.IsCancellationRequested)
        {
            // Only the type: an exception's message is not guaranteed to leave credentials out.
            _unitOfWork.DiscardChanges();
            LogRefreshFailed(_logger, connection.Id, exception.GetType().FullName);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The client secret of connection {ConnectionId} was replaced")]
    private static partial void LogReplaced(ILogger logger, Guid connectionId);

    [LoggerMessage(Level = LogLevel.Error, Message = "The refresh after the secret of connection {ConnectionId} was replaced failed with {ExceptionType}; the connection is unchanged and the owner can replace the secret again or re-authorize")]
    private static partial void LogRefreshFailed(ILogger logger, Guid connectionId, string? exceptionType);
}

internal abstract record ReplaceConnectionSecretOutcome
{
    private ReplaceConnectionSecretOutcome()
    {
    }

    public sealed record Replaced : ReplaceConnectionSecretOutcome;

    public sealed record NotFound : ReplaceConnectionSecretOutcome;

    public sealed record Refused(Dictionary<string, string[]> Errors) : ReplaceConnectionSecretOutcome;

    // Another writer saved the connection while the secret was replaced; nothing was stored.
    public sealed record Conflict : ReplaceConnectionSecretOutcome;
}

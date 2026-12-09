using CretFlow.Api.Data;

namespace CretFlow.Api.Connections;

// The secret is write-only: it is replaced here and never read back. The connection keeps its state. A save that
// loses to another writer of the connection answers Conflict without a second try: the secret was meant for the app
// details the owner saw, and a re-authorization may have changed them.
internal sealed partial class ReplaceConnectionSecret(
    IConnectionRepository connections,
    IUnitOfWork unitOfWork,
    ICredentialProtector protector,
    ILogger<ReplaceConnectionSecret> logger)
{
    private readonly IConnectionRepository _connections = connections;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly ICredentialProtector _protector = protector;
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
        return new ReplaceConnectionSecretOutcome.Replaced();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The client secret of connection {ConnectionId} was replaced")]
    private static partial void LogReplaced(ILogger logger, Guid connectionId);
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

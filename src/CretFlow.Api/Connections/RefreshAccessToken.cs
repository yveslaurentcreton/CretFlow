using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Api.Connections;

// Redeems a connection's stored refresh token for a new access token. A new refresh token from the provider is
// stored in the same save as the refresh time; without one the stored token stays. Nothing is sent for a connection
// that needs re-authorization; its attention item was last seen then. A failure for good (an OAuth error that needs the
// owner, a missing scope, another account, values that do not decrypt) moves the connection to ReauthorizationRequired
// and raises its attention item in the same save, and its access token in memory is revoked in the same step; any
// other failure leaves the connection as it is (REQ-010). Every save runs under the
// connection's version check: one that loses to another writer of the connection, such as a re-authorization, discards
// what this refresh learned, so the outcome is TemporarilyUnavailable and the next refresh uses what that writer
// stored. The one refresh directly after the secret of a connection rejected for its client was replaced is the only
// one sent for a connection that needs re-authorization: success connects it again and resolves its item, a failure for
// good keeps it set aside with what the provider answered now.
internal sealed partial class RefreshAccessToken(
    IConnectionRepository connections,
    IUnitOfWork unitOfWork,
    AuthorizationProfiles profiles,
    ICredentialProtector protector,
    ITokenEndpointClient tokenEndpoint,
    AccessTokenCache accessTokens,
    ConnectionAttention attention,
    TimeProvider timeProvider,
    ILogger<RefreshAccessToken> logger)
{
    private readonly IConnectionRepository _connections = connections;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly AuthorizationProfiles _profiles = profiles;
    private readonly ICredentialProtector _protector = protector;
    private readonly ITokenEndpointClient _tokenEndpoint = tokenEndpoint;
    private readonly AccessTokenCache _accessTokens = accessTokens;
    private readonly ConnectionAttention _attention = attention;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<RefreshAccessToken> _logger = logger;

    public async Task<TokenRefreshOutcome> ExecuteAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var connection = await _connections.FindAsync(connectionId, cancellationToken);
        if (connection is null || connection.State is ConnectionState.Pending || connection.RefreshToken is not { } storedRefreshToken)
        {
            return new TokenRefreshOutcome.NotConnected();
        }

        if (connection is { State: ConnectionState.ReauthorizationRequired, Reason: { } reason })
        {
            await SeeAgainAsync(connection, cancellationToken);
            return new TokenRefreshOutcome.ReauthorizationRequired(reason);
        }

        return await RefreshAsync(connection, storedRefreshToken, cancellationToken);
    }

    // The connection is the one whose secret this unit of work just replaced and saved.
    public async Task<TokenRefreshOutcome> RefreshAfterSecretReplacedAsync(Connection connection, CancellationToken cancellationToken)
    {
        if (!connection.AwaitsRefreshAfterSecretReplaced || connection.RefreshToken is not { } storedRefreshToken)
        {
            return new TokenRefreshOutcome.TemporarilyUnavailable("the connection does not wait for a refresh after its secret was replaced");
        }

        return await RefreshAsync(connection, storedRefreshToken, cancellationToken);
    }

    private async Task<TokenRefreshOutcome> RefreshAsync(Connection connection, ProtectedCredential storedRefreshToken, CancellationToken cancellationToken)
    {
        if (_profiles.Find(connection.Provider) is not { } profile)
        {
            return new TokenRefreshOutcome.TemporarilyUnavailable("no authorization profile for the provider");
        }

        var refreshToken = Unprotect(CredentialKind.RefreshToken, storedRefreshToken);
        var secret = connection.ClientSecret is { } storedSecret ? Unprotect(CredentialKind.ClientSecret, storedSecret) : null;
        if (refreshToken is null || (connection.ClientSecret is not null && secret is null))
        {
            return await FailForGoodAsync(connection, new RefreshFailure(ReauthorizationReason.KeysMissing), cancellationToken);
        }

        var settings = connection.Settings;
        var requestedScopes = profile.GetRequestedScopes(settings, connection.RequiredScopes);
        var answer = await _tokenEndpoint.RequestAsync(
            new TokenEndpointRequest
            {
                TokenEndpoint = profile.GetEndpoints(settings).TokenEndpoint,
                Parameters = RefreshParameters(profile, settings, refreshToken, secret, requestedScopes),
                SendOnce = false,
            },
            cancellationToken);
        return answer switch
        {
            TokenEndpointAnswer.Issued issued => await AcceptAsync(connection, profile, requestedScopes, issued.Response, cancellationToken),
            TokenEndpointAnswer.Refused refused => await FailForGoodAsync(connection, RefreshFailure.Refused(refused.Error, profile), cancellationToken),
            TokenEndpointAnswer.Unavailable unavailable => new TokenRefreshOutcome.TemporarilyUnavailable(unavailable.Cause),
            TokenEndpointAnswer.EndpointNotAllowed => new TokenRefreshOutcome.TemporarilyUnavailable("the token endpoint is not one of CretFlow's provider hosts"),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }

    private static List<KeyValuePair<string, string>> RefreshParameters(
        IAuthorizationProfile profile,
        ProviderSettings settings,
        string refreshToken,
        string? secret,
        IReadOnlyList<string> requestedScopes)
    {
        var parameters = new List<KeyValuePair<string, string>>
        {
            new("grant_type", "refresh_token"),
            new("refresh_token", refreshToken),
            new("client_id", settings.ClientId),
        };
        if (secret is not null)
        {
            parameters.Add(new("client_secret", secret));
        }

        return TokenParameters.WithProfileParameters(parameters, profile, settings, requestedScopes);
    }

    private async Task<TokenRefreshOutcome> AcceptAsync(
        Connection connection,
        IAuthorizationProfile profile,
        IReadOnlyList<string> requestedScopes,
        TokenResponse response,
        CancellationToken cancellationToken)
    {
        var reading = profile.ReadTokenResponse(connection.Settings, new TokenResponseContext(TokenResponseKind.Refresh, requestedScopes, response));
        if (reading is not TokenResponseReading.Accepted accepted)
        {
            var failure = reading switch
            {
                TokenResponseReading.PermissionMissing missing => new RefreshFailure(ReauthorizationReason.ScopeMissing) { Scope = missing.Permission },
                TokenResponseReading.AccountRejected rejected => new RefreshFailure(ReauthorizationReason.GrantRejected) { Detail = rejected.Detail },
                TokenResponseReading.RefreshTokenMissing => new RefreshFailure(ReauthorizationReason.GrantRejected) { Detail = "The provider's answer has no refresh token." },
                _ => throw new System.Diagnostics.UnreachableException(),
            };
            return await FailForGoodAsync(connection, failure, cancellationToken);
        }

        if (accepted.Account is { } account && account.Key != connection.AccountKey)
        {
            return await FailForGoodAsync(connection, new RefreshFailure(ReauthorizationReason.GrantRejected) { Detail = "The provider answered for another account." }, cancellationToken);
        }

        var missingScopes = connection.RequiredScopes.Where(scope => accepted.GrantedScopes?.Contains(scope) == false).Order(StringComparer.Ordinal).ToList();
        if (missingScopes.Count > 0)
        {
            return await FailForGoodAsync(connection, new RefreshFailure(ReauthorizationReason.ScopeMissing) { Scope = string.Join(' ', missingScopes) }, cancellationToken);
        }

        var now = _timeProvider.GetUtcNow();
        var wasSetAside = connection.State is ConnectionState.ReauthorizationRequired;
        var newRefreshToken = response.RefreshToken is { Length: > 0 } rotated ? _protector.Protect(CredentialKind.RefreshToken, rotated) : (ProtectedCredential?)null;
        var grantExpiresAt = accepted.GrantLifetime is { } lifetime ? (now + lifetime).UtcDateTime : (DateTime?)null;
        if (connection.RecordRefresh(newRefreshToken, accepted.GrantedScopes, now.UtcDateTime, grantExpiresAt) is ConnectionChange.Refused)
        {
            return new TokenRefreshOutcome.TemporarilyUnavailable("the connection changed during the refresh");
        }

        if (wasSetAside)
        {
            await _attention.ConnectedAsync(connection, now.UtcDateTime, cancellationToken);
        }

        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
            LogLostToAnotherWriter(_logger, connection.Id);
            return new TokenRefreshOutcome.TemporarilyUnavailable("the connection changed during the refresh");
        }

        LogRefreshed(_logger, connection.Id, newRefreshToken is not null);
        if (wasSetAside)
        {
            LogConnectedAfterSecretReplaced(_logger, connection.Id);
        }

        return new TokenRefreshOutcome.Refreshed(CachedAccessToken.From(response, now), connection.Version);
    }

    private string? Unprotect(CredentialKind kind, ProtectedCredential value) =>
        _protector.Unprotect(kind, value) is CredentialUnprotection.Unprotected unprotected ? unprotected.Value : null;

    // Sets the connection aside in one save under its version check, and revokes its access token in memory in the
    // same step: before the save, so no caller is handed it while the save runs, and after it, so a token of an
    // earlier version of the connection is not remembered again.
    private async Task<TokenRefreshOutcome> FailForGoodAsync(Connection connection, RefreshFailure failure, CancellationToken cancellationToken)
    {
        if (connection.RequireReauthorization(failure.Reason, failure.ProviderCode) is ConnectionChange.Refused)
        {
            return new TokenRefreshOutcome.TemporarilyUnavailable("the connection changed during the refresh");
        }

        await _attention.NeedsReauthorizationAsync(connection, failure, _timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        _accessTokens.Forget(connection.Id);
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
            LogLostToAnotherWriter(_logger, connection.Id);
            return new TokenRefreshOutcome.TemporarilyUnavailable("the connection changed during the refresh");
        }

        _accessTokens.Revoke(connection.Id, connection.Version);
        LogReauthorizationRequired(_logger, connection.Id, failure.Reason, failure.ProviderCode);
        return new TokenRefreshOutcome.PermanentFailure(failure.Reason, failure.ProviderCode, failure.Scope ?? failure.Detail);
    }

    // Only when the item was last seen: the answer stays "re-authorization required" whether or not that is recorded.
    // The item may change between this read and its save, as when a re-authorization completes at that moment and
    // resolves it; the save then loses on the item's version (S-055), and the item is read once more: still open, it is
    // seen now; resolved, nothing is left to note.
    private async Task SeeAgainAsync(Connection connection, CancellationToken cancellationToken)
    {
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    if (await _attention.StillNeedsReauthorizationAsync(connection, _timeProvider.GetUtcNow().UtcDateTime, cancellationToken))
                    {
                        await _unitOfWork.SaveChangesAsync(cancellationToken);
                    }

                    return;
                }
                catch (ConcurrentUpdateException) when (attempt < 2)
                {
                    _unitOfWork.DiscardChanges();
                }
            }
        }
        catch (Exception exception) when (exception is Microsoft.Data.Sqlite.SqliteException or Microsoft.EntityFrameworkCore.DbUpdateException or ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
            LogNotSeenAgain(_logger, connection.Id, exception.GetType().FullName);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "When the attention item of connection {ConnectionId} was last seen could not be recorded ({ExceptionType})")]
    private static partial void LogNotSeenAgain(ILogger logger, Guid connectionId, string? exceptionType);

    [LoggerMessage(Level = LogLevel.Information, Message = "The access token of connection {ConnectionId} was refreshed; a new refresh token was stored: {Rotated}")]
    private static partial void LogRefreshed(ILogger logger, Guid connectionId, bool rotated);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connection {ConnectionId} is connected again: the refresh after its secret was replaced succeeded")]
    private static partial void LogConnectedAfterSecretReplaced(ILogger logger, Guid connectionId);

    [LoggerMessage(Level = LogLevel.Information, Message = "The refresh of connection {ConnectionId} was discarded: the connection changed while the token endpoint answered or before its outcome was saved")]
    private static partial void LogLostToAnotherWriter(ILogger logger, Guid connectionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection {ConnectionId} needs re-authorization: its refresh failed for good ({Reason} {ProviderCode}); no token is requested for it until the owner re-authorizes")]
    private static partial void LogReauthorizationRequired(ILogger logger, Guid connectionId, ReauthorizationReason reason, string? providerCode);
}

// Why a refresh failed for good: the reason the connection shows, the provider's code and OAuth error as they were sent
// (never its description), a missing scope, or what did not match.
internal sealed record RefreshFailure(ReauthorizationReason Reason)
{
    public string? ProviderCode { get; init; }

    public string? OAuthError { get; init; }

    public IReadOnlyList<long> ErrorCodes { get; init; } = [];

    public string? Scope { get; init; }

    public string? Detail { get; init; }

    public static RefreshFailure Refused(ProviderError error, IAuthorizationProfile profile) => new(RefreshFailures.ReasonFor(error.Error))
    {
        ProviderCode = Bounded(profile.ExplainError(error, ProviderErrorStage.Refresh).Code),
        OAuthError = Bounded(error.Error),
        ErrorCodes = error.ErrorCodes ?? [],
    };

    // A code is shown as it was sent, up to the length the connection stores.
    private static string Bounded(string value) =>
        value.Length <= ConnectionColumns.ProviderCodeMaximumLength ? value : value[..ConnectionColumns.ProviderCodeMaximumLength];
}

// The OAuth errors of a refresh that need the owner, by the reason the connection shows (REQ-010, S-015). An error
// CretFlow does not know counts as a rejected grant.
internal static class RefreshFailures
{
    public static ReauthorizationReason ReasonFor(string error) => error switch
    {
        "admin_policy_enforced" => ReauthorizationReason.PolicyBlocked,
        "invalid_client" or "unauthorized_client" or "deleted_client" => ReauthorizationReason.ClientRejected,
        _ => ReauthorizationReason.GrantRejected,
    };
}

internal abstract record TokenRefreshOutcome
{
    private TokenRefreshOutcome()
    {
    }

    // ConnectionVersion is the connection's version after the save that recorded the refresh.
    public sealed record Refreshed(CachedAccessToken Token, long ConnectionVersion) : TokenRefreshOutcome;

    // No such connection, or one that was never authorized.
    public sealed record NotConnected : TokenRefreshOutcome;

    // The connection already needs re-authorization; nothing was sent.
    public sealed record ReauthorizationRequired(ReauthorizationReason Reason) : TokenRefreshOutcome;

    // A failure that a repetition would only repeat. ProviderCode is the provider's code verbatim; Detail names a
    // missing scope or what did not match.
    public sealed record PermanentFailure(ReauthorizationReason Reason, string? ProviderCode, string? Detail) : TokenRefreshOutcome;

    // Transient, after the retries of the token client; the connection's state is unchanged.
    public sealed record TemporarilyUnavailable(string Cause) : TokenRefreshOutcome;
}

using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Api.Connections;

// Redeems a connection's stored refresh token for a new access token. A new refresh token from the provider is
// stored in the same save as the refresh time; without one the stored token stays. Nothing is sent for a connection
// that needs re-authorization. A failure that is not transient comes back as a PermanentFailure with its reason; this
// use case leaves the connection's state as it is (S-015 moves it). A save that loses to another writer of the
// connection, such as a re-authorization, discards the token response: the outcome is TemporarilyUnavailable and
// the next refresh uses what that writer stored.
internal sealed partial class RefreshAccessToken(
    IConnectionRepository connections,
    IUnitOfWork unitOfWork,
    AuthorizationProfiles profiles,
    ICredentialProtector protector,
    ITokenEndpointClient tokenEndpoint,
    TimeProvider timeProvider,
    ILogger<RefreshAccessToken> logger)
{
    private readonly IConnectionRepository _connections = connections;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly AuthorizationProfiles _profiles = profiles;
    private readonly ICredentialProtector _protector = protector;
    private readonly ITokenEndpointClient _tokenEndpoint = tokenEndpoint;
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
            return new TokenRefreshOutcome.ReauthorizationRequired(reason);
        }

        if (_profiles.Find(connection.Provider) is not { } profile)
        {
            return new TokenRefreshOutcome.TemporarilyUnavailable("no authorization profile for the provider");
        }

        var refreshToken = Unprotect(CredentialKind.RefreshToken, storedRefreshToken);
        var secret = connection.ClientSecret is { } storedSecret ? Unprotect(CredentialKind.ClientSecret, storedSecret) : null;
        if (refreshToken is null || (connection.ClientSecret is not null && secret is null))
        {
            return Permanent(connection, ReauthorizationReason.KeysMissing, providerCode: null, detail: null);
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
            TokenEndpointAnswer.Refused refused => Permanent(connection, RefreshFailures.ReasonFor(refused.Error.Error), profile.ExplainError(refused.Error, ProviderErrorStage.Refresh).Code, detail: null),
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
            return reading switch
            {
                TokenResponseReading.PermissionMissing missing => Permanent(connection, ReauthorizationReason.ScopeMissing, providerCode: null, missing.Permission),
                TokenResponseReading.AccountRejected rejected => Permanent(connection, ReauthorizationReason.GrantRejected, providerCode: null, rejected.Detail),
                TokenResponseReading.RefreshTokenMissing => Permanent(connection, ReauthorizationReason.GrantRejected, providerCode: null, "The provider's answer has no refresh token."),
                _ => throw new System.Diagnostics.UnreachableException(),
            };
        }

        if (accepted.Account is { } account && account.Key != connection.AccountKey)
        {
            return Permanent(connection, ReauthorizationReason.GrantRejected, providerCode: null, "The provider answered for another account.");
        }

        var missingScopes = connection.RequiredScopes.Where(scope => accepted.GrantedScopes?.Contains(scope) == false).Order(StringComparer.Ordinal).ToList();
        if (missingScopes.Count > 0)
        {
            return Permanent(connection, ReauthorizationReason.ScopeMissing, providerCode: null, string.Join(' ', missingScopes));
        }

        var now = _timeProvider.GetUtcNow();
        var newRefreshToken = response.RefreshToken is { Length: > 0 } rotated ? _protector.Protect(CredentialKind.RefreshToken, rotated) : (ProtectedCredential?)null;
        var grantExpiresAt = accepted.GrantLifetime is { } lifetime ? (now + lifetime).UtcDateTime : (DateTime?)null;
        if (connection.RecordRefresh(newRefreshToken, accepted.GrantedScopes, now.UtcDateTime, grantExpiresAt) is ConnectionChange.Refused)
        {
            return new TokenRefreshOutcome.TemporarilyUnavailable("the connection changed during the refresh");
        }

        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            LogLostToAnotherWriter(_logger, connection.Id);
            return new TokenRefreshOutcome.TemporarilyUnavailable("the connection changed during the refresh");
        }

        LogRefreshed(_logger, connection.Id, newRefreshToken is not null);
        return new TokenRefreshOutcome.Refreshed(CachedAccessToken.From(response, now));
    }

    private string? Unprotect(CredentialKind kind, ProtectedCredential value) =>
        _protector.Unprotect(kind, value) is CredentialUnprotection.Unprotected unprotected ? unprotected.Value : null;

    private TokenRefreshOutcome.PermanentFailure Permanent(Connection connection, ReauthorizationReason reason, string? providerCode, string? detail)
    {
        LogPermanentFailure(_logger, connection.Id, reason, providerCode);
        return new TokenRefreshOutcome.PermanentFailure(reason, providerCode, detail);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The access token of connection {ConnectionId} was refreshed; a new refresh token was stored: {Rotated}")]
    private static partial void LogRefreshed(ILogger logger, Guid connectionId, bool rotated);

    [LoggerMessage(Level = LogLevel.Information, Message = "The refresh of connection {ConnectionId} was discarded: the connection changed while the token endpoint answered")]
    private static partial void LogLostToAnotherWriter(ILogger logger, Guid connectionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The refresh of connection {ConnectionId} failed for good: {Reason} {ProviderCode}")]
    private static partial void LogPermanentFailure(ILogger logger, Guid connectionId, ReauthorizationReason reason, string? providerCode);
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

    public sealed record Refreshed(CachedAccessToken Token) : TokenRefreshOutcome;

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

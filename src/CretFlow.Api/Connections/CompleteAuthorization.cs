using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Api.Connections;

// Completes an authorization with the provider's answer, from the redirect endpoint or a pasted address (S-014).
// The state must belong to a pending authorization of this browser that has not expired or been used; it is marked
// used before the code is redeemed, so a replay redeems nothing. The grant is checked (scopes, account, the one
// account per app registration rule) and stored with the connection in one save; a refused grant changes nothing on
// the connection. Once the authorization is used, the redemption and the save run on the application's stopping token,
// not the request's, so a browser that leaves does not cut a code that the provider may already have redeemed; and
// any failure from then on is recorded as the outcome instead of leaving the authorization used without one. A
// re-authorization that would take from the connection the scope a flow at detail level "full" needs is refused before
// the code is redeemed, under ConnectionUseGate.
internal sealed partial class CompleteAuthorization(
    IPendingAuthorizationRepository pendingAuthorizations,
    IConnectionRepository connections,
    IUnitOfWork unitOfWork,
    AuthorizationProfiles profiles,
    ICredentialProtector protector,
    ITokenEndpointClient tokenEndpoint,
    AccessTokenCache accessTokens,
    ConnectionAttention attention,
    TimeProvider timeProvider,
    IHostApplicationLifetime lifetime,
    ILogger<CompleteAuthorization> logger,
    IConnectionUsage usage,
    ConnectionUseGate useGate)
{
    private readonly IPendingAuthorizationRepository _pendingAuthorizations = pendingAuthorizations;
    private readonly IConnectionRepository _connections = connections;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly AuthorizationProfiles _profiles = profiles;
    private readonly ICredentialProtector _protector = protector;
    private readonly ITokenEndpointClient _tokenEndpoint = tokenEndpoint;
    private readonly AccessTokenCache _accessTokens = accessTokens;
    private readonly ConnectionAttention _attention = attention;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly IHostApplicationLifetime _lifetime = lifetime;
    private readonly ILogger<CompleteAuthorization> _logger = logger;
    private readonly IConnectionUsage _usage = usage;
    private readonly ConnectionUseGate _useGate = useGate;

    // The access token of a completed grant and its connection, remembered only once the grant is saved.
    private CachedAccessToken? _grantedAccessToken;
    private Connection? _grantedConnection;

    public async Task<CompleteAuthorizationOutcome> ExecuteAsync(AuthorizationAnswer answer, CancellationToken cancellationToken)
    {
        if (answer.Code is null && answer.Error is null)
        {
            return Refused(AuthorizationAnswerRefusal.NoResult, pendingAuthorizationId: null);
        }

        var pending = await _pendingAuthorizations.FindByStateAsync(answer.State, cancellationToken);
        if (pending is null || (answer.ConnectionId is { } connectionId && pending.ConnectionId != connectionId))
        {
            return Refused(AuthorizationAnswerRefusal.Unknown, pendingAuthorizationId: null);
        }

        if (answer.BrowserBinding is null || !pending.IsBoundTo(answer.BrowserBinding))
        {
            return Refused(AuthorizationAnswerRefusal.OtherBrowser, pending.Id);
        }

        switch (pending.Use(Now()))
        {
            case PendingAuthorizationUse.AlreadyUsed:
                return Refused(AuthorizationAnswerRefusal.AlreadyUsed, pending.Id);
            case PendingAuthorizationUse.Expired:
                return Refused(AuthorizationAnswerRefusal.Expired, pending.Id);
        }

        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            return Refused(AuthorizationAnswerRefusal.AlreadyUsed, pending.Id);
        }

        var stopping = _lifetime.ApplicationStopping;
        try
        {
            if (pending.Reconfiguration is null)
            {
                await RedeemAsync(pending, answer, stopping);
                await _unitOfWork.SaveChangesAsync(stopping);
            }
            else
            {
                // New required scopes may narrow the connection: the check of the flows that read it at "full" and the
                // save run under the gate that saving a definition holds, so no save lands in between (S-046).
                await _useGate.RunAsync(
                    async () =>
                    {
                        await RedeemAsync(pending, answer, stopping);
                        return await _unitOfWork.SaveChangesAsync(stopping);
                    },
                    stopping);
            }

            if (_grantedAccessToken is { } accessToken && _grantedConnection is { } granted)
            {
                _accessTokens.Remember(pending.ConnectionId, accessToken, granted.Version);
            }
        }
        catch (ConcurrentUpdateException)
        {
            // Another writer changed or removed the connection since it was read: nothing of this grant is stored.
            return await RecordFailureAsync(pending, AuthorizationFailureReason.ConnectionChanged, stopping);
        }
        catch (Exception exception)
        {
            // Only the type: a message may quote what the provider or a profile answered.
            LogRedemptionFailed(_logger, pending.Id, pending.ConnectionId, exception.GetType().FullName);
            return await RecordFailureAsync(pending, AuthorizationFailureReason.Interrupted, stopping);
        }

        return pending.Outcome is PendingAuthorizationOutcome.Completed
            ? new CompleteAuthorizationOutcome.Completed(pending.ConnectionId, pending.Id)
            : new CompleteAuthorizationOutcome.Failed(pending.ConnectionId, pending.Id);
    }

    // Records the outcome on the pending authorization and, on success, the grant on the connection.
    private async Task RedeemAsync(PendingAuthorization pending, AuthorizationAnswer answer, CancellationToken cancellationToken)
    {
        var connection = await _connections.FindAsync(pending.ConnectionId, cancellationToken);
        var profile = connection is null ? null : _profiles.Find(connection.Provider);
        if (connection is null || profile is null)
        {
            Refuse(pending, AuthorizationFailureReason.ProviderUnavailable, "CretFlow cannot connect to this provider.");
            return;
        }

        if (answer.Error is { } error)
        {
            var providerError = new ProviderError(error, answer.ErrorDescription, []);
            FailAtProvider(pending, providerError, ProviderErrorStage.Redirect, profile);
            return;
        }

        // App details that keep the secret take the connection's as it is now; a replacement after this read loses the
        // version check of the save.
        var appDetails = pending.Reconfiguration?.AppDetailsFor(connection);
        if (appDetails?.CheckSecret(connection.Provider) is { } check and not SecretCheck.Accepted)
        {
            // The secret kept is gone or no longer fits, as after another re-authorization towards a registration
            // without one: nothing is redeemed.
            Refuse(pending, AuthorizationFailureReason.AppDetailsRefused, check.ToError()?.Message);
            return;
        }

        var settings = appDetails?.Settings ?? connection.Settings;

        // A flow saved at "full" after a re-authorization back to basic started, while the connection still granted the
        // scope, would be left without it (REQ-007): nothing is redeemed, the owner changes that flow first.
        if (pending.Reconfiguration is { } reconfiguration
            && !profile.GetRequiredScopes(settings, CalendarDetail.Full).IsSubsetOf(reconfiguration.RequiredScopes)
            && await _usage.ListFullDetailReadersAsync(connection.Id, cancellationToken) is [_, ..] readers)
        {
            Refuse(pending, AuthorizationFailureReason.FullDetailInUse, string.Join(", ", readers.Select(reader => reader.Name)));
            return;
        }

        var secret = appDetails is null ? connection.ClientSecret : appDetails.ClientSecret;
        var verifier = Unprotect(CredentialKind.PkceVerifier, pending.PkceVerifier);
        var plainSecret = secret is { } protectedSecret ? Unprotect(CredentialKind.ClientSecret, protectedSecret) : null;
        if (verifier is null || (secret is not null && plainSecret is null))
        {
            Refuse(pending, AuthorizationFailureReason.CredentialsUnreadable, detail: null);
            return;
        }

        var requestedScopes = pending.RequestedScopes.Order(StringComparer.Ordinal).ToList();
        var tokenAnswer = await _tokenEndpoint.RequestAsync(
            new TokenEndpointRequest
            {
                TokenEndpoint = profile.GetEndpoints(settings).TokenEndpoint,
                Parameters = RedemptionParameters(profile, settings, pending, answer.Code!, verifier, plainSecret, requestedScopes),
                SendOnce = true,
            },
            cancellationToken);
        switch (tokenAnswer)
        {
            case TokenEndpointAnswer.Issued issued:
                await AcceptAsync(pending, connection, profile, settings, requestedScopes, issued.Response, cancellationToken);
                break;
            case TokenEndpointAnswer.Refused refused:
                FailAtProvider(pending, refused.Error, ProviderErrorStage.Redemption, profile);
                break;
            case TokenEndpointAnswer.Unavailable unavailable:
                Refuse(pending, AuthorizationFailureReason.ProviderUnavailable, unavailable.Cause);
                break;
            case TokenEndpointAnswer.EndpointNotAllowed:
                Refuse(pending, AuthorizationFailureReason.ProviderUnavailable, "The token endpoint is not one of CretFlow's provider hosts.");
                break;
            default:
                throw new System.Diagnostics.UnreachableException();
        }
    }

    private static List<KeyValuePair<string, string>> RedemptionParameters(
        IAuthorizationProfile profile,
        ProviderSettings settings,
        PendingAuthorization pending,
        string code,
        string verifier,
        string? secret,
        IReadOnlyList<string> requestedScopes)
    {
        var parameters = new List<KeyValuePair<string, string>>
        {
            new("grant_type", "authorization_code"),
            new("code", code),
            new("redirect_uri", pending.RedirectUri),
            new("client_id", settings.ClientId),
        };
        if (profile.UsesPkce)
        {
            parameters.Add(new("code_verifier", verifier));
        }

        if (secret is not null)
        {
            parameters.Add(new("client_secret", secret));
        }

        return TokenParameters.WithProfileParameters(parameters, profile, settings, requestedScopes);
    }

    private async Task AcceptAsync(
        PendingAuthorization pending,
        Connection connection,
        IAuthorizationProfile profile,
        ProviderSettings settings,
        IReadOnlyList<string> requestedScopes,
        TokenResponse response,
        CancellationToken cancellationToken)
    {
        switch (profile.ReadTokenResponse(settings, new TokenResponseContext(TokenResponseKind.Redemption, requestedScopes, response)))
        {
            case TokenResponseReading.PermissionMissing missing:
                Refuse(pending, AuthorizationFailureReason.ScopeMissing, missing.Permission);
                return;
            case TokenResponseReading.RefreshTokenMissing:
                Refuse(pending, AuthorizationFailureReason.RefreshTokenMissing, detail: null);
                return;
            case TokenResponseReading.AccountRejected rejected:
                Refuse(pending, AuthorizationFailureReason.AccountRejected, rejected.Detail);
                return;
            case TokenResponseReading.Accepted { Account: null }:
                Refuse(pending, AuthorizationFailureReason.AccountRejected, "The provider's answer names no account.");
                return;
            case TokenResponseReading.Accepted accepted:
                await GrantAsync(pending, connection, settings, response, accepted, cancellationToken);
                return;
            default:
                throw new System.Diagnostics.UnreachableException();
        }
    }

    private async Task GrantAsync(
        PendingAuthorization pending,
        Connection connection,
        ProviderSettings settings,
        TokenResponse response,
        TokenResponseReading.Accepted accepted,
        CancellationToken cancellationToken)
    {
        var account = accepted.Account!;
        if (response.RefreshToken is not { Length: > 0 } refreshToken)
        {
            Refuse(pending, AuthorizationFailureReason.RefreshTokenMissing, detail: null);
            return;
        }

        var existing = await _connections.FindByAccountAsync(connection.Provider, settings.ClientId, account.Key, cancellationToken);
        if (existing is not null && existing.Id != connection.Id)
        {
            Refuse(pending, AuthorizationFailureReason.DuplicateAccount, existing.Id.ToString());
            return;
        }

        var now = _timeProvider.GetUtcNow();
        var completion = connection.CompleteAuthorization(
            new AuthorizationGrant
            {
                Account = account,
                RefreshToken = _protector.Protect(CredentialKind.RefreshToken, refreshToken),
                GrantedScopes = accepted.GrantedScopes ?? connection.GrantedScopes,
                GrantExpiresAt = accepted.GrantLifetime is { } lifetime ? (now + lifetime).UtcDateTime : null,
                Reconfiguration = pending.Reconfiguration,
            },
            now.UtcDateTime);
        switch (completion)
        {
            case AuthorizationCompletion.Completed:
                await _attention.ConnectedAsync(connection, now.UtcDateTime, cancellationToken);
                await _attention.CheckSecretAsync(connection, now.UtcDateTime, cancellationToken);
                pending.Complete();
                _grantedAccessToken = CachedAccessToken.From(response, now);
                _grantedConnection = connection;
                LogCompleted(_logger, pending.Id, connection.Id);
                break;
            case AuthorizationCompletion.AccountMismatch:
                Refuse(pending, AuthorizationFailureReason.AccountMismatch, detail: null);
                break;
            case AuthorizationCompletion.ScopesMissing missing:
                Refuse(pending, AuthorizationFailureReason.ScopeMissing, string.Join(' ', missing.Scopes));
                break;
            case AuthorizationCompletion.AppDetailsRefused refused:
                Refuse(pending, AuthorizationFailureReason.AppDetailsRefused, refused.Check.ToError()?.Message);
                break;
            default:
                throw new System.Diagnostics.UnreachableException();
        }
    }

    // On fresh data, as the outcome the wizard shows. A pending authorization that is gone was removed with its
    // connection; one whose outcome cannot be saved reads as failed once its lifetime is over.
    private async Task<CompleteAuthorizationOutcome> RecordFailureAsync(PendingAuthorization pending, AuthorizationFailureReason reason, CancellationToken cancellationToken)
    {
        LogRefusedGrant(_logger, pending.Id, pending.ConnectionId, reason);
        try
        {
            _unitOfWork.DiscardChanges();
            var fresh = await _pendingAuthorizations.FindAsync(pending.Id, cancellationToken);
            if (fresh is { Outcome: PendingAuthorizationOutcome.Pending, UsedAt: not null })
            {
                fresh.Refuse(reason, detail: null);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }
        }
        catch (Exception exception)
        {
            _unitOfWork.DiscardChanges();
            LogOutcomeNotRecorded(_logger, pending.Id, exception.GetType().FullName);
        }

        return new CompleteAuthorizationOutcome.Failed(pending.ConnectionId, pending.Id);
    }

    private string? Unprotect(CredentialKind kind, ProtectedCredential value) =>
        _protector.Unprotect(kind, value) is CredentialUnprotection.Unprotected unprotected ? unprotected.Value : null;

    private void FailAtProvider(PendingAuthorization pending, ProviderError providerError, ProviderErrorStage stage, IAuthorizationProfile profile)
    {
        pending.FailAtProvider(providerError, profile.ExplainError(providerError, stage).Code, stage);
        LogFailedAtProvider(_logger, pending.Id, pending.ConnectionId, pending.ProviderCode!);
    }

    private void Refuse(PendingAuthorization pending, AuthorizationFailureReason reason, string? detail)
    {
        pending.Refuse(reason, detail);
        LogRefusedGrant(_logger, pending.Id, pending.ConnectionId, reason);
    }

    private CompleteAuthorizationOutcome.Refused Refused(AuthorizationAnswerRefusal refusal, Guid? pendingAuthorizationId)
    {
        LogAnswerRefused(_logger, refusal, pendingAuthorizationId);
        return new CompleteAuthorizationOutcome.Refused(refusal);
    }

    private DateTime Now() => _timeProvider.GetUtcNow().UtcDateTime;

    [LoggerMessage(Level = LogLevel.Warning, Message = "An authorization answer was refused and nothing was redeemed: {Refusal}, pending authorization {AuthorizationId}")]
    private static partial void LogAnswerRefused(ILogger logger, AuthorizationAnswerRefusal refusal, Guid? authorizationId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Authorization {AuthorizationId} of connection {ConnectionId} completed")]
    private static partial void LogCompleted(ILogger logger, Guid authorizationId, Guid connectionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Authorization {AuthorizationId} of connection {ConnectionId} failed at the provider: {ProviderCode}")]
    private static partial void LogFailedAtProvider(ILogger logger, Guid authorizationId, Guid connectionId, string providerCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "Authorization {AuthorizationId} of connection {ConnectionId} failed while its code was redeemed or its grant stored: {ExceptionType}")]
    private static partial void LogRedemptionFailed(ILogger logger, Guid authorizationId, Guid connectionId, string? exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The outcome of authorization {AuthorizationId} could not be recorded ({ExceptionType}); it reads as failed once its lifetime is over")]
    private static partial void LogOutcomeNotRecorded(ILogger logger, Guid authorizationId, string? exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Authorization {AuthorizationId} of connection {ConnectionId} was not completed: {Reason}")]
    private static partial void LogRefusedGrant(ILogger logger, Guid authorizationId, Guid connectionId, AuthorizationFailureReason reason);
}

// The provider's answer to an authorization request, as the redirect or a pasted address carries it. Code is set
// unless Error is. ConnectionId is the connection the owner completes from, for a pasted address; the redirect
// endpoint does not know it.
internal sealed class AuthorizationAnswer
{
    public required string State { get; init; }

    public required string? BrowserBinding { get; init; }

    public string? Code { get; init; }

    public string? Error { get; init; }

    public string? ErrorDescription { get; init; }

    public Guid? ConnectionId { get; init; }

    public override string ToString() => nameof(AuthorizationAnswer);
}

// Why an answer was refused before anything was redeemed.
internal enum AuthorizationAnswerRefusal
{
    // Neither a code nor an error: nothing was looked up.
    NoResult,
    Unknown,
    OtherBrowser,
    Expired,
    AlreadyUsed,
}

internal abstract record CompleteAuthorizationOutcome
{
    private CompleteAuthorizationOutcome()
    {
    }

    public sealed record Completed(Guid ConnectionId, Guid AuthorizationId) : CompleteAuthorizationOutcome;

    // The authorization was used and its failure recorded on it; GetAuthorization reads it.
    public sealed record Failed(Guid ConnectionId, Guid AuthorizationId) : CompleteAuthorizationOutcome;

    public sealed record Refused(AuthorizationAnswerRefusal Refusal) : CompleteAuthorizationOutcome;
}

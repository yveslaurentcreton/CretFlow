using CretFlow.Connectors.Authorization;

namespace CretFlow.Api.Connections;

// The outcome of an authorization, as the wizard reads it: a failure carries the provider's code and description
// with the explanation of the profile's catalogue, or CretFlow's own explanation when CretFlow refused the grant.
internal sealed class GetAuthorization(
    IPendingAuthorizationRepository pendingAuthorizations,
    IConnectionRepository connections,
    AuthorizationProfiles profiles,
    TimeProvider timeProvider)
{
    private readonly IPendingAuthorizationRepository _pendingAuthorizations = pendingAuthorizations;
    private readonly IConnectionRepository _connections = connections;
    private readonly AuthorizationProfiles _profiles = profiles;
    private readonly TimeProvider _timeProvider = timeProvider;

    public async Task<AuthorizationState?> ExecuteAsync(Guid connectionId, Guid authorizationId, CancellationToken cancellationToken)
    {
        var pending = await _pendingAuthorizations.FindAsync(authorizationId, cancellationToken);
        if (pending is null || pending.ConnectionId != connectionId)
        {
            return null;
        }

        var status = pending.StatusAt(_timeProvider.GetUtcNow().UtcDateTime);
        var failure = status is PendingAuthorizationStatus.Failed ? await FailureAsync(pending, cancellationToken) : null;
        return new AuthorizationState(pending.Id, pending.ConnectionId, status, pending.ExpiresAt, failure);
    }

    private async Task<AuthorizationFailure> FailureAsync(PendingAuthorization pending, CancellationToken cancellationToken)
    {
        var reason = pending.FailureReason ?? AuthorizationFailureReason.Interrupted;
        if (reason is not AuthorizationFailureReason.ProviderError)
        {
            // Which account a connection can use is the provider's matter, and so is what to do about one it cannot.
            var ownProfile = reason is AuthorizationFailureReason.AccountRejected ? await ProfileAsync(pending, cancellationToken) : null;
            var (explanation, action) = OwnExplanation(reason, pending.FailureDetail, ownProfile);
            return new AuthorizationFailure(reason, ProviderCode: null, OAuthError: null, Description: null, explanation, action, GuideSection: null, pending.FailureDetail);
        }

        var profile = await ProfileAsync(pending, cancellationToken);
        var providerError = new ProviderError(pending.OAuthError!, pending.ProviderDescription, pending.ProviderErrorCodes);
        var catalogue = profile?.ExplainError(providerError, pending.ProviderErrorStage ?? ProviderErrorStage.Redemption);
        return new AuthorizationFailure(
            reason,
            pending.ProviderCode,
            pending.OAuthError,
            pending.ProviderDescription,
            catalogue?.Explanation,
            catalogue?.Action,
            catalogue?.GuideSection,
            Detail: null);
    }

    private async Task<IAuthorizationProfile?> ProfileAsync(PendingAuthorization pending, CancellationToken cancellationToken)
    {
        var connection = await _connections.FindAsync(pending.ConnectionId, cancellationToken);
        return connection is null ? null : _profiles.Find(connection.Provider);
    }

    // CretFlow's own explanation of a refusal and what to do, worked out from the stored reason and detail each time an
    // outcome is read and stored nowhere, so a refusal recorded earlier reads with the texts of today. The action for an
    // account the connection cannot use is its provider's (S-053); without a profile for the provider there is none.
    // The setup guides quote these texts (SetupGuideMessagesTests).
    internal static (string Explanation, string? Action) OwnExplanation(AuthorizationFailureReason reason, string? detail, IAuthorizationProfile? profile) => reason switch
    {
        AuthorizationFailureReason.ProviderUnavailable => ("The provider could not be reached or was busy, so the sign-in code was not redeemed.", "Try again."),
        AuthorizationFailureReason.ScopeMissing => ($"The sign-in did not grant every permission CretFlow needs. Missing: {detail}.", "Sign in again and grant every permission on the consent screen."),
        AuthorizationFailureReason.AccountMismatch => ("You signed in with another account than the one this connection uses.", "Sign in again with the account of this connection."),
        AuthorizationFailureReason.AccountRejected => ($"The provider answered for an account this connection cannot use: {detail}", profile?.AccountRejectedAction),
        AuthorizationFailureReason.DuplicateAccount => ("Another connection already uses this account through this app registration.", "Use the existing connection."),
        AuthorizationFailureReason.RefreshTokenMissing => ("The provider issued no refresh token, so CretFlow could not keep the connection.", "Check the app registration and sign in again."),
        AuthorizationFailureReason.CredentialsUnreadable => ("CretFlow cannot read the credentials of this sign-in with its current keys.", "Start the sign-in again, and enter the client secret again if you are asked."),
        AuthorizationFailureReason.Interrupted => ("CretFlow could not finish this sign-in, so nothing of it was stored.", "Try again."),
        AuthorizationFailureReason.ConnectionChanged => ("The connection changed while you signed in, so this sign-in was not stored.", "Try again."),
        AuthorizationFailureReason.AppDetailsRefused => ($"The app details do not fit this registration: {detail}", "Correct the app details and sign in again."),
        AuthorizationFailureReason.FullDetailInUse => ($"A flow that reads this connection with full details was saved while you signed in, and it needs the permission this sign-in gives up: {detail}. Nothing was changed.", "Set that flow to a lower detail level first, then sign in again."),
        _ => throw new System.Diagnostics.UnreachableException(),
    };
}

internal sealed record AuthorizationState(Guid AuthorizationId, Guid ConnectionId, PendingAuthorizationStatus Status, DateTime ExpiresAt, AuthorizationFailure? Failure);

// ProviderCode, OAuthError and Description are the provider's, shown verbatim; Explanation, Action and GuideSection
// come from the profile's catalogue for a provider error, which leaves them null for a code it does not know.
internal sealed record AuthorizationFailure(
    AuthorizationFailureReason Reason,
    string? ProviderCode,
    string? OAuthError,
    string? Description,
    string? Explanation,
    string? Action,
    string? GuideSection,
    string? Detail);

namespace CretFlow.Connectors.Authorization;

// What a provider contributes to the shared OAuth client. Every member is pure: no I/O, no clock, no state.
public interface IAuthorizationProfile
{
    // One of ProviderKeys.
    string ProviderKey { get; }

    bool UsesPkce { get; }

    ProviderSettingsValidation ValidateSettings(ProviderSettingsCandidate candidate);

    AuthorizationEndpoints GetEndpoints(ProviderSettings settings);

    AuthorizationRedirect GetRedirect(ProviderSettings settings, Uri publicUrl);

    // The scopes a connection with these settings must be granted for the calendar detail its flows read; stored as
    // the connection's required scopes.
    IReadOnlySet<string> GetRequiredScopes(ProviderSettings settings, CalendarDetail calendarDetail);

    // The scopes to ask for, given the connection's required scopes; granted scopes are reported in the same form.
    IReadOnlyList<string> GetRequestedScopes(ProviderSettings settings, IReadOnlySet<string> requiredScopes);

    // Parameters beyond the ones the shared client sends (client_id, response_type, redirect_uri, scope, state, PKCE).
    IReadOnlyList<KeyValuePair<string, string>> GetAuthorizationParameters(ProviderSettings settings, AuthorizationRequestContext context);

    // Parameters beyond the ones the shared client sends (grant_type, code or refresh_token, redirect_uri,
    // code_verifier, client_id, client_secret).
    IReadOnlyList<KeyValuePair<string, string>> GetTokenParameters(ProviderSettings settings, IReadOnlyList<string> requestedScopes);

    TokenResponseReading ReadTokenResponse(ProviderSettings settings, TokenResponseContext context);

    // Explains the error as it reads at the stage where the provider refused; the code shown does not depend on it.
    ProviderErrorExplanation ExplainError(ProviderError providerError, ProviderErrorStage stage);

    // What the owner does when a sign-in answers for an account this connection cannot use (an AccountRejected
    // reading): the reasons, and so the way out, differ per provider.
    string AccountRejectedAction { get; }

    // What the owner does when a sign-in brought no refresh token: what there is to check is the provider's.
    string RefreshTokenMissingAction { get; }
}

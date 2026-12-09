namespace CretFlow.Connectors.Authorization;

// An OAuth error from the token endpoint or the redirect: the error value, its description and any numeric codes the
// provider added (Microsoft's error_codes).
public sealed record ProviderError(string Error, string? Description, IReadOnlyList<long> ErrorCodes);

// Where the provider refused. The same OAuth error means different things at each stage: invalid_grant at a
// redemption is a code that expired or was used, at a refresh a grant that expired or was revoked.
public enum ProviderErrorStage
{
    // The provider's redirect back to CretFlow, or the address pasted from it, carried the error.
    Redirect,

    // The token endpoint refused to redeem the authorization code.
    Redemption,

    // The token endpoint refused to refresh the access token.
    Refresh,
}

// Code is what the owner sees and quotes, for example AADSTS90094. Explanation and Action are null for a code the
// catalogue does not know; GuideSection is null when no section of the setup guide helps.
public sealed record ProviderErrorExplanation(string Code, string Error, string? Explanation, string? Action, string? GuideSection);

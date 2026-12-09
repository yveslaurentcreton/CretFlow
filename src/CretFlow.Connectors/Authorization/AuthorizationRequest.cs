namespace CretFlow.Connectors.Authorization;

public sealed record AuthorizationEndpoints(Uri AuthorizationEndpoint, Uri TokenEndpoint);

// RegisteredUri is what the owner registers at the provider; RequestUri is what CretFlow sends in the authorization
// and token requests. They differ only for a localhost redirect whose port the provider ignores.
public sealed record AuthorizationRedirect(Uri RegisteredUri, Uri RequestUri, RedirectCompletion Completion);

public enum RedirectCompletion
{
    Automatic,
    PasteBack,
}

// StoredAccountName is null for the first authorization of a connection and the account's name for a
// re-authorization, so a profile can choose between an account picker and a sign-in hint.
public sealed record AuthorizationRequestContext(string? StoredAccountName);

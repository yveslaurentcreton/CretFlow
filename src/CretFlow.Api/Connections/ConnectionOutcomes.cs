using CretFlow.Connectors.Authorization;

namespace CretFlow.Api.Connections;

// What a successful authorization hands the connection. Reconfiguration carries app details that the owner changed
// for this authorization; they take effect only when the completion succeeds.
internal sealed class AuthorizationGrant
{
    public required AuthorizedAccount Account { get; init; }

    public required ProtectedCredential RefreshToken { get; init; }

    public required IReadOnlySet<string> GrantedScopes { get; init; }

    public DateTime? GrantExpiresAt { get; init; }

    public ConnectionReconfiguration? Reconfiguration { get; init; }
}

internal sealed record ConnectionReconfiguration(ConnectionAppDetails AppDetails, IReadOnlySet<string> RequiredScopes);

internal abstract record AuthorizationCompletion
{
    private AuthorizationCompletion()
    {
    }

    public sealed record Completed : AuthorizationCompletion;

    public sealed record AccountMismatch : AuthorizationCompletion;

    public sealed record ScopesMissing(IReadOnlyList<string> Scopes) : AuthorizationCompletion;

    public sealed record AppDetailsRefused(SecretCheck Check) : AuthorizationCompletion;
}

internal abstract record ConnectionChange
{
    private ConnectionChange()
    {
    }

    public sealed record Applied : ConnectionChange;

    // The connection's state or provider does not allow the change; nothing was changed.
    public sealed record Refused : ConnectionChange;
}

internal abstract record SecretReplacement
{
    private SecretReplacement()
    {
    }

    public sealed record Replaced : SecretReplacement;

    public sealed record Refused(SecretCheck Check) : SecretReplacement;
}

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

// App details that a re-authorization changes. The secret is an intention, not a copy: keeping it means the secret and
// expiry date that the connection has when the authorization completes, so a replacement in between stays.
internal sealed record ConnectionReconfiguration(ProviderSettings Settings, ReconfiguredSecret Secret, IReadOnlySet<string> RequiredScopes)
{
    public ConnectionAppDetails AppDetailsFor(Connection connection) => Secret switch
    {
        ReconfiguredSecret.New newSecret => new(Settings, newSecret.Secret, newSecret.ExpiresOn),
        ReconfiguredSecret.None => new(Settings, ClientSecret: null, SecretExpiresOn: null),
        ReconfiguredSecret.Keep => new(Settings, connection.ClientSecret, connection.SecretExpiresOn),
        _ => throw new System.Diagnostics.UnreachableException(),
    };
}

// What a re-authorization does with the client secret when it completes.
internal abstract record ReconfiguredSecret
{
    private ReconfiguredSecret()
    {
    }

    // A secret the owner entered for this authorization, protected, with its optional expiry date.
    public sealed record New(ProtectedCredential Secret, DateOnly? ExpiresOn) : ReconfiguredSecret
    {
        public override string ToString() => nameof(New);
    }

    // The settings describe a registration without a secret: the stored secret and its expiry date go.
    public sealed record None : ReconfiguredSecret;

    // The secret and expiry date that the connection has when the authorization completes.
    public sealed record Keep : ReconfiguredSecret;
}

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

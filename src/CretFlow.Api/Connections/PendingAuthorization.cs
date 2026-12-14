using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Api.Connections;

// One authorization request on its way through the provider. The state and the browser binding are stored only as
// SHA-256 hashes and the PKCE verifier only in protected form; the request can be used once, within its lifetime.
internal sealed class PendingAuthorization
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan Retention = TimeSpan.FromHours(24);
    public const int DescriptionMaximumLength = 2000;

    private PendingAuthorization()
    {
    }

    public Guid Id { get; private set; }

    public Guid ConnectionId { get; private set; }

    public string StateHash { get; private set; } = "";

    public string BrowserBindingHash { get; private set; } = "";

    public ProtectedCredential PkceVerifier { get; private set; }

    public string RedirectUri { get; private set; } = "";

    public IReadOnlySet<string> RequestedScopes { get; private set; } = FrozenSet<string>.Empty;

    public ProviderSettings? ReconfiguredSettings { get; private set; }

    public ProtectedCredential? ReconfiguredClientSecret { get; private set; }

    public DateOnly? ReconfiguredSecretExpiresOn { get; private set; }

    // Null for an authorization started before S-043, which stored a copy of the secret when it started.
    public SecretIntention? ReconfiguredSecretIntention { get; private set; }

    public IReadOnlySet<string>? ReconfiguredRequiredScopes { get; private set; }

    public DateTime CreatedAt { get; private set; }

    public DateTime ExpiresAt { get; private set; }

    public DateTime? UsedAt { get; private set; }

    public PendingAuthorizationOutcome Outcome { get; private set; }

    public AuthorizationFailureReason? FailureReason { get; private set; }

    // The code the owner sees and quotes, such as an AADSTS code, as the profile's catalogue names it.
    public string? ProviderCode { get; private set; }

    // The OAuth error value and the provider's numeric codes, kept so the catalogue can explain them when read.
    public string? OAuthError { get; private set; }

    public IReadOnlyList<long> ProviderErrorCodes { get; private set; } = [];

    public string? ProviderDescription { get; private set; }

    // What CretFlow's own refusal names, such as the missing scope; never a code or token of the grant.
    public string? FailureDetail { get; private set; }

    // Where the provider refused, so the explanation read later is the one for that stage. Null for a failure recorded
    // before S-015, which explained every provider error as a redemption's.
    public ProviderErrorStage? ProviderErrorStage { get; private set; }

    public ConnectionReconfiguration? Reconfiguration =>
        ReconfiguredSettings is null || ReconfiguredRequiredScopes is null
            ? null
            : new ConnectionReconfiguration(ReconfiguredSettings, ReconfiguredSecret, ReconfiguredRequiredScopes);

    // Only a new secret is stored with the authorization. One started before S-043 keeps its meaning: its copy of the
    // secret is applied, and without a copy the secret goes.
    private ReconfiguredSecret ReconfiguredSecret => (ReconfiguredSecretIntention, ReconfiguredClientSecret) switch
    {
        (SecretIntention.Keep, _) => new ReconfiguredSecret.Keep(),
        (SecretIntention.None, _) or (null, null) => new ReconfiguredSecret.None(),
        (SecretIntention.New or null, { } secret) => new ReconfiguredSecret.New(secret, ReconfiguredSecretExpiresOn),
        (SecretIntention.New, null) => throw new InvalidOperationException("A pending authorization with a new secret has no secret stored."),
        _ => throw new System.Diagnostics.UnreachableException(),
    };

    public static PendingAuthorization Start(PendingAuthorizationStart start, DateTime now)
    {
        return new PendingAuthorization
        {
            Id = start.Id,
            ConnectionId = start.ConnectionId,
            StateHash = Hash(start.State),
            BrowserBindingHash = Hash(start.BrowserBinding),
            PkceVerifier = start.PkceVerifier,
            RedirectUri = start.RedirectUri.AbsoluteUri,
            RequestedScopes = start.RequestedScopes.ToFrozenSet(StringComparer.Ordinal),
            ReconfiguredSettings = start.Reconfiguration?.Settings,
            ReconfiguredClientSecret = (start.Reconfiguration?.Secret as ReconfiguredSecret.New)?.Secret,
            ReconfiguredSecretExpiresOn = (start.Reconfiguration?.Secret as ReconfiguredSecret.New)?.ExpiresOn,
            ReconfiguredSecretIntention = start.Reconfiguration?.Secret switch
            {
                null => null,
                ReconfiguredSecret.New => SecretIntention.New,
                ReconfiguredSecret.None => SecretIntention.None,
                ReconfiguredSecret.Keep => SecretIntention.Keep,
                _ => throw new System.Diagnostics.UnreachableException(),
            },
            ReconfiguredRequiredScopes = start.Reconfiguration?.RequiredScopes.ToFrozenSet(StringComparer.Ordinal),
            CreatedAt = now,
            ExpiresAt = now + Lifetime,
            Outcome = PendingAuthorizationOutcome.Pending,
        };
    }

    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public bool IsBoundTo(string browserBinding) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(browserBinding)), Encoding.ASCII.GetBytes(BrowserBindingHash));

    public PendingAuthorizationStatus StatusAt(DateTime now) => Outcome switch
    {
        PendingAuthorizationOutcome.Completed => PendingAuthorizationStatus.Completed,
        PendingAuthorizationOutcome.Failed => PendingAuthorizationStatus.Failed,
        _ when UsedAt is null && now >= ExpiresAt => PendingAuthorizationStatus.Expired,

        // Used, but its outcome was never recorded, as after a crash during the redemption: it failed.
        _ when now >= ExpiresAt => PendingAuthorizationStatus.Failed,
        _ => PendingAuthorizationStatus.Pending,
    };

    // Marks the request used before its code is redeemed, so a replay cannot redeem a second time.
    public PendingAuthorizationUse Use(DateTime now)
    {
        if (UsedAt is not null)
        {
            return new PendingAuthorizationUse.AlreadyUsed();
        }

        if (now >= ExpiresAt)
        {
            return new PendingAuthorizationUse.Expired();
        }

        UsedAt = now;
        return new PendingAuthorizationUse.Used();
    }

    public void Complete()
    {
        EnsureUsedAndOpen();
        Outcome = PendingAuthorizationOutcome.Completed;
    }

    // The provider's answer, as the owner sees it; never a code or token of the grant.
    public void FailAtProvider(ProviderError providerError, string providerCode, ProviderErrorStage stage)
    {
        EnsureUsedAndOpen();
        ProviderErrorStage = stage;
        Outcome = PendingAuthorizationOutcome.Failed;
        FailureReason = AuthorizationFailureReason.ProviderError;
        ProviderCode = Truncate(providerCode, ConnectionColumns.ProviderCodeMaximumLength);
        OAuthError = Truncate(providerError.Error, ConnectionColumns.ProviderCodeMaximumLength);
        ProviderErrorCodes = [.. providerError.ErrorCodes];
        ProviderDescription = providerError.Description is null ? null : Truncate(providerError.Description, DescriptionMaximumLength);
    }

    // CretFlow's own refusal of a grant the provider issued, or a provider that could not be reached.
    public void Refuse(AuthorizationFailureReason reason, string? detail)
    {
        if (reason is AuthorizationFailureReason.ProviderError)
        {
            throw new ArgumentException("A provider error is recorded with FailAtProvider.", nameof(reason));
        }

        EnsureUsedAndOpen();
        Outcome = PendingAuthorizationOutcome.Failed;
        FailureReason = reason;
        FailureDetail = detail is null ? null : Truncate(detail, DescriptionMaximumLength);
    }

    private static string Truncate(string value, int maximumLength) => value.Length <= maximumLength ? value : value[..maximumLength];

    private void EnsureUsedAndOpen()
    {
        if (UsedAt is null || Outcome is not PendingAuthorizationOutcome.Pending)
        {
            throw new InvalidOperationException("An outcome is recorded once, for a pending authorization that was used.");
        }
    }
}

// State and BrowserBinding are the plain values; only their hashes are stored.
internal sealed class PendingAuthorizationStart
{
    public required Guid Id { get; init; }

    public required Guid ConnectionId { get; init; }

    public required string State { get; init; }

    public required string BrowserBinding { get; init; }

    public required ProtectedCredential PkceVerifier { get; init; }

    public required Uri RedirectUri { get; init; }

    public required IReadOnlyList<string> RequestedScopes { get; init; }

    public ConnectionReconfiguration? Reconfiguration { get; init; }
}

// How a pending authorization stores its ReconfiguredSecret.
internal enum SecretIntention
{
    New,
    None,
    Keep,
}

internal enum PendingAuthorizationOutcome
{
    Pending,
    Completed,
    Failed,
}

internal enum AuthorizationFailureReason
{
    // The provider answered with an OAuth error, at the redirect or from its token endpoint.
    ProviderError,

    // The provider could not be reached or answered with a transient failure; the owner tries again.
    ProviderUnavailable,
    ScopeMissing,
    AccountMismatch,
    AccountRejected,
    DuplicateAccount,
    RefreshTokenMissing,

    // The key ring cannot decrypt the verifier or the client secret.
    CredentialsUnreadable,
    AppDetailsRefused,

    // Another writer changed or removed the connection while the code was redeemed; nothing of the grant was stored.
    ConnectionChanged,

    // The re-authorization would narrow the connection's scopes while a flow reads it at detail level "full", saved after
    // the re-authorization started (S-046); nothing was redeemed. The detail names the flows.
    FullDetailInUse,

    // The redemption ended without an outcome: CretFlow failed while it redeemed the code or stored the grant, or
    // stopped. A used authorization without an outcome reads so once its lifetime is over.
    Interrupted,
}

internal enum PendingAuthorizationStatus
{
    Pending,
    Completed,
    Failed,
    Expired,
}

internal abstract record PendingAuthorizationUse
{
    private PendingAuthorizationUse()
    {
    }

    public sealed record Used : PendingAuthorizationUse;

    public sealed record AlreadyUsed : PendingAuthorizationUse;

    public sealed record Expired : PendingAuthorizationUse;
}

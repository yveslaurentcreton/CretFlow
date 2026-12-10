using System.Collections.Frozen;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Api.Connections;

// One account at one provider, through the owner's own app registration. Credentials are held only in protected
// form; the states follow the diagram of the connection's life: Pending until the first authorization, then
// Connected, or ReauthorizationRequired until the owner authorizes again or the key ring returns.
internal sealed class Connection
{
    public const int LabelMaximumLength = 100;

    // REQ-012: the warning starts this many days before the secret's expiry date.
    public const int SecretWarningDays = 30;

    private readonly List<ConnectionCalendar> _calendars = [];

    // Set when the secret of a connection rejected for its client is replaced, and only on this instance: the one
    // refresh that follows the replacement may leave ReauthorizationRequired (S-015). Never stored, so it ends with the
    // request that replaced the secret.
    private bool _refreshAfterSecretReplaced;

    private Connection()
    {
    }

    public Guid Id { get; private set; }

    // Advanced by the database context on every save that changes the connection or its calendars, and checked by
    // it: a save of a connection that changed since it was read throws ConcurrentUpdateException and stores nothing.
    public long Version { get; private set; }

    public string Provider { get; private set; } = "";

    public string Label { get; private set; } = "";

    public string NormalizedLabel { get; private set; } = "";

    public string ClientId { get; private set; } = "";

    public string? TenantId { get; private set; }

    public RegistrationShape? Shape { get; private set; }

    public CalendarAccess? CalendarAccess { get; private set; }

    public RedirectChoice RedirectChoice { get; private set; }

    public ProtectedCredential? ClientSecret { get; private set; }

    public DateOnly? SecretExpiresOn { get; private set; }

    public string? AccountKey { get; private set; }

    public string? AccountName { get; private set; }

    public ProtectedCredential? RefreshToken { get; private set; }

    public IReadOnlySet<string> GrantedScopes { get; private set; } = FrozenSet<string>.Empty;

    public IReadOnlySet<string> RequiredScopes { get; private set; } = FrozenSet<string>.Empty;

    public ConnectionState State { get; private set; }

    public ReauthorizationReason? Reason { get; private set; }

    public string? ProviderCode { get; private set; }

    public DateTime? ConsentedAt { get; private set; }

    public DateTime? LastRefreshAt { get; private set; }

    public DateTime? GrantExpiresAt { get; private set; }

    public string? TargetCalendarId { get; private set; }

    public string? TargetCalendarName { get; private set; }

    public IReadOnlyList<ConnectionCalendar> Calendars => _calendars;

    public ProviderSettings Settings => new()
    {
        ClientId = ClientId,
        TenantId = TenantId,
        Shape = Shape,
        CalendarAccess = CalendarAccess,
        RedirectChoice = RedirectChoice,
    };

    public bool IsSufficient => MissingScopes(GrantedScopes, RequiredScopes).Count == 0;

    // Only a Microsoft 365 Web registration's secret has an expiry date that the owner may enter.
    public bool HasSecretExpiry => Provider == ProviderKeys.Microsoft365 && Shape == RegistrationShape.Web && ClientSecret is not null;

    // The secret of this connection rejected for its client was just replaced, and no refresh was recorded since.
    public bool AwaitsRefreshAfterSecretReplaced => _refreshAfterSecretReplaced && IsClientRejected;

    private bool IsClientRejected => State is ConnectionState.ReauthorizationRequired && Reason is ReauthorizationReason.ClientRejected;

    // Throws for details that break the secret rules: the caller checks them first and answers the owner.
    public static Connection Create(Guid id, string provider, string label, ConnectionAppDetails appDetails, IEnumerable<string> requiredScopes)
    {
        if (appDetails.CheckSecret(provider) is not SecretCheck.Accepted)
        {
            throw new ArgumentException("The app details break the secret rules of the provider.", nameof(appDetails));
        }

        var connection = new Connection
        {
            Id = id,
            Provider = provider,
            State = ConnectionState.Pending,
            RequiredScopes = Scopes(requiredScopes),
        };
        connection.Rename(label);
        connection.Apply(appDetails);
        return connection;
    }

    // A Microsoft 365 public client has no secret; every other registration needs one. Only a Microsoft 365 Web
    // registration has an expiry date.
    public static SecretCheck CheckSecret(string provider, ProviderSettings settings, bool hasSecret, bool hasExpiry)
    {
        var isMicrosoft365 = provider == ProviderKeys.Microsoft365;
        if (isMicrosoft365 && settings.Shape == RegistrationShape.Public)
        {
            return hasSecret ? SecretCheck.SecretForbidden
                : hasExpiry ? SecretCheck.ExpiryForbidden
                : SecretCheck.Accepted;
        }

        if (!hasSecret)
        {
            return SecretCheck.SecretRequired;
        }

        var allowsExpiry = isMicrosoft365 && settings.Shape == RegistrationShape.Web;
        return hasExpiry && !allowsExpiry ? SecretCheck.ExpiryForbidden : SecretCheck.Accepted;
    }

    public static string NormalizeLabel(string label) => label.Trim().ToUpperInvariant();

    // REQ-012, in UTC dates: from 30 days before the expiry date up to and including it the secret expires soon, and
    // after it the secret has expired. Without a date nothing is known, so nothing is warned of.
    public SecretWarning? SecretWarningOn(DateOnly today)
    {
        if (!HasSecretExpiry || SecretExpiresOn is not { } expiresOn)
        {
            return null;
        }

        return today > expiresOn ? SecretWarning.SecretExpired
            : today >= expiresOn.AddDays(-SecretWarningDays) ? SecretWarning.SecretExpiresSoon
            : null;
    }

    public void Rename(string label)
    {
        var trimmed = label.Trim();
        if (trimmed.Length is 0 or > LabelMaximumLength)
        {
            throw new ArgumentException($"A label has 1 to {LabelMaximumLength} characters.", nameof(label));
        }

        Label = trimmed;
        NormalizedLabel = NormalizeLabel(trimmed);
    }

    // Refused for another account than the stored one, and for a grant without every required scope. A refused
    // completion changes nothing.
    public AuthorizationCompletion CompleteAuthorization(AuthorizationGrant grant, DateTime now)
    {
        if (AccountKey is not null && AccountKey != grant.Account.Key)
        {
            return new AuthorizationCompletion.AccountMismatch();
        }

        var appDetails = grant.Reconfiguration?.AppDetailsFor(this);
        if (appDetails?.CheckSecret(Provider) is { } check and not SecretCheck.Accepted)
        {
            return new AuthorizationCompletion.AppDetailsRefused(check);
        }

        var grantedScopes = Scopes(grant.GrantedScopes);
        var requiredScopes = grant.Reconfiguration is null ? RequiredScopes : Scopes(grant.Reconfiguration.RequiredScopes);
        var missingScopes = MissingScopes(grantedScopes, requiredScopes);
        if (missingScopes.Count > 0)
        {
            return new AuthorizationCompletion.ScopesMissing(missingScopes);
        }

        if (appDetails is not null)
        {
            Apply(appDetails);
        }

        AccountKey = grant.Account.Key;
        AccountName = grant.Account.Name;
        RefreshToken = grant.RefreshToken;
        GrantedScopes = grantedScopes;
        RequiredScopes = requiredScopes;
        GrantExpiresAt = grant.GrantExpiresAt;
        ConsentedAt = now;
        MoveTo(ConnectionState.Connected);
        return new AuthorizationCompletion.Completed();
    }

    // A null refresh token keeps the stored one, which is how a provider without rotation answers; null granted
    // scopes keep the stored ones, and so does a null grant expiry (Google's time-based access, when it is returned).
    // Only from Connected, with one exception: the refresh directly after the secret of a connection rejected for its
    // client was replaced connects it again.
    public ConnectionChange RecordRefresh(ProtectedCredential? newRefreshToken, IEnumerable<string>? grantedScopes, DateTime now, DateTime? grantExpiresAt = null)
    {
        if (AwaitsRefreshAfterSecretReplaced)
        {
            _refreshAfterSecretReplaced = false;
            MoveTo(ConnectionState.Connected);
        }
        else if (State is not ConnectionState.Connected)
        {
            return new ConnectionChange.Refused();
        }

        if (newRefreshToken is { } refreshToken)
        {
            RefreshToken = refreshToken;
        }

        if (grantedScopes is not null)
        {
            GrantedScopes = Scopes(grantedScopes);
        }

        if (grantExpiresAt is { } expiresAt)
        {
            GrantExpiresAt = expiresAt;
        }

        LastRefreshAt = now;
        return new ConnectionChange.Applied();
    }

    // Only from Connected, with the same exception as a refresh: the refresh directly after the secret was replaced
    // failed for good, so the connection stays set aside with what the provider answered now.
    public ConnectionChange RequireReauthorization(ReauthorizationReason reason, string? providerCode)
    {
        if (AwaitsRefreshAfterSecretReplaced)
        {
            _refreshAfterSecretReplaced = false;
        }
        else if (State is not ConnectionState.Connected)
        {
            return new ConnectionChange.Refused();
        }

        MoveTo(ConnectionState.ReauthorizationRequired, reason, providerCode);
        return new ConnectionChange.Applied();
    }

    // Only for missing keys: the stored values were never touched, so a key ring that decrypts them again is enough.
    public ConnectionChange RestoreAfterKeysReturned()
    {
        if (State is not ConnectionState.ReauthorizationRequired || Reason is not ReauthorizationReason.KeysMissing)
        {
            return new ConnectionChange.Refused();
        }

        MoveTo(ConnectionState.Connected);
        return new ConnectionChange.Applied();
    }

    public SecretReplacement ReplaceSecret(ProtectedCredential secret, DateOnly? expiresOn)
    {
        var check = CheckSecret(Provider, Settings, hasSecret: true, hasExpiry: expiresOn is not null);
        if (check is not SecretCheck.Accepted)
        {
            return new SecretReplacement.Refused(check);
        }

        ClientSecret = secret;
        SecretExpiresOn = expiresOn;
        _refreshAfterSecretReplaced = IsClientRejected;
        return new SecretReplacement.Replaced();
    }

    // Google offers no list of the calendars created under calendar.app.created, so CretFlow keeps its own.
    public ConnectionChange RecordCreatedCalendar(string calendarId, string name)
    {
        if (Provider != ProviderKeys.Google || CalendarAccess is not Connectors.Authorization.CalendarAccess.Created)
        {
            return new ConnectionChange.Refused();
        }

        if (_calendars.Find(calendar => calendar.CalendarId == calendarId) is { } known)
        {
            known.Rename(name);
        }
        else
        {
            _calendars.Add(new ConnectionCalendar(calendarId, name));
        }

        return new ConnectionChange.Applied();
    }

    public ConnectionChange ChooseTargetCalendar(string calendarId, string name)
    {
        if (Provider != ProviderKeys.Google)
        {
            return new ConnectionChange.Refused();
        }

        TargetCalendarId = calendarId;
        TargetCalendarName = name;
        return new ConnectionChange.Applied();
    }

    private void Apply(ConnectionAppDetails appDetails)
    {
        ClientId = appDetails.Settings.ClientId;
        TenantId = appDetails.Settings.TenantId;
        Shape = appDetails.Settings.Shape;
        CalendarAccess = appDetails.Settings.CalendarAccess;
        RedirectChoice = appDetails.Settings.RedirectChoice;
        ClientSecret = appDetails.ClientSecret;
        SecretExpiresOn = appDetails.SecretExpiresOn;
    }

    private void MoveTo(ConnectionState state, ReauthorizationReason? reason = null, string? providerCode = null)
    {
        State = state;
        Reason = reason;
        ProviderCode = providerCode;
    }

    private static FrozenSet<string> Scopes(IEnumerable<string> scopes) => scopes.ToFrozenSet(StringComparer.Ordinal);

    private static List<string> MissingScopes(IReadOnlySet<string> grantedScopes, IReadOnlySet<string> requiredScopes) =>
        requiredScopes.Where(scope => !grantedScopes.Contains(scope)).Order(StringComparer.Ordinal).ToList();
}

internal enum SecretWarning
{
    SecretExpiresSoon,
    SecretExpired,
}

internal enum ConnectionState
{
    Pending,
    Connected,
    ReauthorizationRequired,
}

using System.Collections.Frozen;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Connectors.Microsoft365;

// Microsoft 365 with the owner's own app registration, against the tenant-specific authority. Two shapes: Web, a
// confidential client with a secret and the public redirect, and Mobile and desktop, a public client without a secret
// and the localhost redirect. The tenant and client ids are GUIDs, and both endpoints are built from the tenant id
// only after it parsed as one, so common, organizations, consumers or a domain name never reach a request.
public sealed class Microsoft365AuthorizationProfile : IAuthorizationProfile
{
    public const string AuthorityHost = "login.microsoftonline.com";
    public const string CallbackPath = "oauth/callback";
    public const string LocalhostCallbackPath = "cretflow/oauth/callback";

    private static readonly Uri RegisteredLocalhostRedirect = new($"http://localhost/{LocalhostCallbackPath}");

    // The order of the scope parameter, in the authorization and the token request alike.
    private static readonly string[] ScopeOrder =
        [Microsoft365Scopes.OfflineAccess, Microsoft365Scopes.OpenId, Microsoft365Scopes.Profile];

    public string ProviderKey => ProviderKeys.Microsoft365;

    public bool UsesPkce => true;

    public ProviderSettingsValidation ValidateSettings(ProviderSettingsCandidate candidate)
    {
        var settings = candidate.Settings;
        var errors = new List<ProviderSettingsError>();
        var clientId = NormalizedGuid(settings.ClientId);
        var tenantId = NormalizedGuid(settings.TenantId);
        if (clientId is null)
        {
            errors.Add(new(ProviderSettingsFields.ClientId, Microsoft365Texts.Get("Settings.ClientIdNotAGuid")));
        }

        if (tenantId is null)
        {
            errors.Add(new(ProviderSettingsFields.TenantId, Microsoft365Texts.Get("Settings.TenantIdNotAGuid")));
        }

        errors.AddRange(ShapeErrors(candidate));
        return errors.Count > 0
            ? new ProviderSettingsValidation.Invalid(errors)
            : new ProviderSettingsValidation.Valid(settings with { ClientId = clientId!, TenantId = tenantId });
    }

    public AuthorizationEndpoints GetEndpoints(ProviderSettings settings)
    {
        var authority = Authority(settings);
        return new AuthorizationEndpoints(new Uri(authority, "authorize"), new Uri(authority, "token"));
    }

    public AuthorizationRedirect GetRedirect(ProviderSettings settings, Uri publicUrl)
    {
        if (settings.Shape is not RegistrationShape.Public)
        {
            var redirect = new Uri(WithTrailingSlash(publicUrl), CallbackPath);
            return new AuthorizationRedirect(redirect, redirect, RedirectCompletion.Automatic);
        }

        // Microsoft ignores the port of a localhost redirect, so CretFlow at http://localhost on any port is reached
        // directly; anywhere else the browser lands on a localhost address that does not load, and the owner pastes it.
        return IsLocal(publicUrl)
            ? new AuthorizationRedirect(RegisteredLocalhostRedirect, new Uri($"http://localhost:{publicUrl.Port}/{LocalhostCallbackPath}"), RedirectCompletion.Automatic)
            : new AuthorizationRedirect(RegisteredLocalhostRedirect, RegisteredLocalhostRedirect, RedirectCompletion.PasteBack);
    }

    // Calendars.Read replaces Calendars.ReadBasic for the detail level "full"; it is never required beside it, since a
    // grant of Calendars.Read does not count as Calendars.ReadBasic.
    public IReadOnlySet<string> GetRequiredScopes(ProviderSettings settings, CalendarDetail calendarDetail) =>
        FrozenSet.Create(
            StringComparer.Ordinal,
            Microsoft365Scopes.OfflineAccess,
            Microsoft365Scopes.OpenId,
            calendarDetail is CalendarDetail.Full ? Microsoft365Scopes.CalendarsRead : Microsoft365Scopes.CalendarsReadBasic);

    // Calendars.Read replaces Calendars.ReadBasic when the connection requires it (detail level "full", M-003).
    // Nothing for another resource.
    public IReadOnlyList<string> GetRequestedScopes(ProviderSettings settings, IReadOnlySet<string> requiredScopes)
    {
        var calendarScope = requiredScopes.Any(scope => Microsoft365Scopes.AreSame(scope, Microsoft365Scopes.CalendarsRead))
            ? Microsoft365Scopes.CalendarsRead
            : Microsoft365Scopes.CalendarsReadBasic;
        return [.. ScopeOrder, calendarScope];
    }

    // response_mode=query only: a form_post answer is a cross-site POST, which carries neither the session cookie nor
    // the browser binding.
    public IReadOnlyList<KeyValuePair<string, string>> GetAuthorizationParameters(ProviderSettings settings, AuthorizationRequestContext context) =>
        context.StoredAccountName is { Length: > 0 } accountName
            ? [new("response_mode", "query"), new("login_hint", accountName)]
            : [new("response_mode", "query"), new("prompt", "select_account")];

    public IReadOnlyList<KeyValuePair<string, string>> GetTokenParameters(ProviderSettings settings, IReadOnlyList<string> requestedScopes) =>
        [new("scope", string.Join(' ', requestedScopes.OrderBy(ScopePosition).ThenBy(scope => scope, StringComparer.Ordinal)))];

    public TokenResponseReading ReadTokenResponse(ProviderSettings settings, TokenResponseContext context) =>
        Microsoft365TokenResponse.Read(settings, context);

    public ProviderErrorExplanation ExplainError(ProviderError providerError, ProviderErrorStage stage) => Microsoft365ErrorCatalogue.Explain(providerError, stage);

    // The usual rejection is an account of another tenant than the connection's, such as a personal Microsoft account.
    public string AccountRejectedAction => Microsoft365Texts.Get("AccountRejected.Action");

    // A redemption without a refresh token reads as the missing permission offline_access (Microsoft365TokenResponse), so
    // this is the action of a refusal that only a reading which let one through could cause.
    public string RefreshTokenMissingAction => Microsoft365Texts.Get("RefreshTokenMissing.Action");

    // What the owner needs to register the app, from the same rules as the requests, so the two cannot disagree. The
    // calendar permission comes first: it is the one the owner chooses; the others every connection needs.
    public Microsoft365SetupFacts GetSetupFacts(Uri publicUrl)
    {
        var permissions = new[] { Microsoft365Scopes.CalendarsReadBasic, Microsoft365Scopes.OfflineAccess, Microsoft365Scopes.OpenId, Microsoft365Scopes.Profile }
            .Select(scope => Microsoft365Scopes.ShortName(scope))
            .Select(name => new Microsoft365PermissionFacts(name, Microsoft365Texts.Get($"Permission.{name}")))
            .ToList();
        return new Microsoft365SetupFacts([ShapeFacts(RegistrationShape.Web, publicUrl), ShapeFacts(RegistrationShape.Public, publicUrl)], permissions);
    }

    private Microsoft365ShapeFacts ShapeFacts(RegistrationShape shape, Uri publicUrl)
    {
        var redirect = GetRedirect(new ProviderSettings { ClientId = "", Shape = shape, RedirectChoice = RedirectChoiceOf(shape) }, publicUrl);
        var notAllowed = shape is RegistrationShape.Web && !AcceptsWebRedirect(publicUrl) ? Microsoft365Texts.Get("Settings.WebNeedsHttps") : null;
        return new Microsoft365ShapeFacts(shape, Microsoft365Texts.Get($"Platform.{shape}"), redirect.RegisteredUri, redirect.Completion, notAllowed is null, notAllowed);
    }

    private static IEnumerable<ProviderSettingsError> ShapeErrors(ProviderSettingsCandidate candidate)
    {
        if (candidate.Settings.Shape is not { } shape)
        {
            yield return new(ProviderSettingsFields.Shape, Microsoft365Texts.Get("Settings.ShapeRequired"));
            yield break;
        }

        if (candidate.Settings.RedirectChoice != RedirectChoiceOf(shape))
        {
            yield return new(ProviderSettingsFields.RedirectChoice, Microsoft365Texts.Get("Settings.RedirectFollowsShape"));
        }

        if (shape is not RegistrationShape.Web)
        {
            yield break;
        }

        if (!AcceptsWebRedirect(candidate.PublicUrl))
        {
            yield return new(ProviderSettingsFields.Shape, Microsoft365Texts.Get("Settings.WebNeedsHttps"));
        }

        if (!candidate.HasSecret)
        {
            yield return new(ProviderSettingsFields.Secret, Microsoft365Texts.Get("Settings.WebNeedsSecret"));
        }
    }

    private static RedirectChoice RedirectChoiceOf(RegistrationShape shape) =>
        shape is RegistrationShape.Web ? RedirectChoice.Public : RedirectChoice.Localhost;

    // Microsoft accepts http for a Web redirect only on localhost.
    private static bool AcceptsWebRedirect(Uri publicUrl) =>
        publicUrl.Scheme == Uri.UriSchemeHttps || IsLocalhost(publicUrl);

    // CretFlow itself runs at http://localhost, without a path.
    private static bool IsLocal(Uri publicUrl) =>
        publicUrl.Scheme == Uri.UriSchemeHttp && IsLocalhost(publicUrl) && publicUrl.AbsolutePath == "/";

    private static bool IsLocalhost(Uri publicUrl) => string.Equals(publicUrl.IdnHost, "localhost", StringComparison.OrdinalIgnoreCase);

    private static Uri WithTrailingSlash(Uri publicUrl) =>
        publicUrl.AbsoluteUri.EndsWith('/') ? publicUrl : new Uri(publicUrl.AbsoluteUri + "/");

    // Throws for settings that never passed ValidateSettings: no endpoint is built from anything but a tenant GUID.
    private static Uri Authority(ProviderSettings settings) =>
        Guid.TryParseExact(settings.TenantId, "D", out var tenantId) && tenantId != Guid.Empty
            ? new Uri($"https://{AuthorityHost}/{tenantId:D}/oauth2/v2.0/")
            : throw new ArgumentException("The tenant id of the settings is not a GUID.", nameof(settings));

    private static string? NormalizedGuid(string? value) =>
        Guid.TryParseExact(value?.Trim(), "D", out var guid) && guid != Guid.Empty ? guid.ToString("D") : null;

    private static int ScopePosition(string scope)
    {
        var position = Array.FindIndex(ScopeOrder, known => known == scope);
        return position < 0 ? ScopeOrder.Length : position;
    }
}

public sealed record Microsoft365SetupFacts(IReadOnlyList<Microsoft365ShapeFacts> Shapes, IReadOnlyList<Microsoft365PermissionFacts> Permissions);

// RedirectUri is the address the owner registers under Platform. NotAllowedReason says why the shape does not work
// with CretFlow's public URL; it is null when the shape is allowed.
public sealed record Microsoft365ShapeFacts(
    RegistrationShape Shape,
    string Platform,
    Uri RedirectUri,
    RedirectCompletion Completion,
    bool Allowed,
    string? NotAllowedReason);

// Name as the app registration's API permissions list it, with what it allows CretFlow.
public sealed record Microsoft365PermissionFacts(string Name, string Meaning);

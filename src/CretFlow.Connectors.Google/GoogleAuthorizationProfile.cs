using System.Collections.Frozen;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Connectors.Google;

// Google with the owner's own OAuth client of type Web application, which always has a client secret. Two redirects:
// the public one on CretFlow's public URL, which Google accepts only on a public top-level domain or localhost, and
// the localhost one with the exact port, completed by paste-back unless CretFlow itself runs at localhost. Every
// authorization asks for offline access with consent, so the redemption brings a refresh token, and for exactly the
// scopes of the calendar access the owner chose, without earlier grants.
public sealed class GoogleAuthorizationProfile : IAuthorizationProfile
{
    public const string ClientIdSuffix = ".apps.googleusercontent.com";
    public const string CallbackPath = "oauth/callback";
    public const string LocalhostCallbackPath = "cretflow/oauth/callback";

    public static readonly Uri AuthorizationEndpoint = new("https://accounts.google.com/o/oauth2/v2/auth");
    public static readonly Uri TokenEndpoint = new("https://oauth2.googleapis.com/token");

    private static readonly Uri LocalhostRedirect = new($"http://localhost/{LocalhostCallbackPath}");

    public string ProviderKey => ProviderKeys.Google;

    public bool UsesPkce => true;

    public ProviderSettingsValidation ValidateSettings(ProviderSettingsCandidate candidate)
    {
        var settings = candidate.Settings;
        var clientId = settings.ClientId.Trim();
        var errors = new List<ProviderSettingsError>();
        if (!IsGoogleClientId(clientId))
        {
            errors.Add(new(ProviderSettingsFields.ClientId, GoogleTexts.Get("Settings.ClientIdNotAGoogleClientId")));
        }

        if (settings.CalendarAccess is null)
        {
            errors.Add(new(ProviderSettingsFields.CalendarAccess, GoogleTexts.Get("Settings.CalendarAccessRequired")));
        }

        if (settings.RedirectChoice is RedirectChoice.Public && PublicRedirectRefusal(candidate.PublicUrl) is { } refusal)
        {
            // The setup facts give the cause alone, beside the localhost redirect; a client of the API also gets the way out.
            errors.Add(new(ProviderSettingsFields.RedirectChoice, $"{refusal} {GoogleTexts.Format("Redirect.UseLocalhost", LocalhostRedirectOf(candidate.PublicUrl))}"));
        }

        if (!candidate.HasSecret)
        {
            errors.Add(new(ProviderSettingsFields.Secret, GoogleTexts.Get("Settings.SecretRequired")));
        }

        return errors.Count > 0
            ? new ProviderSettingsValidation.Invalid(errors)
            : new ProviderSettingsValidation.Valid(settings with { ClientId = clientId });
    }

    public AuthorizationEndpoints GetEndpoints(ProviderSettings settings) => new(AuthorizationEndpoint, TokenEndpoint);

    // Google does not document that it ignores the port of a localhost redirect for a Web application client, so the
    // localhost redirect carries CretFlow's own port when it runs at localhost, and none (port 80) otherwise.
    public AuthorizationRedirect GetRedirect(ProviderSettings settings, Uri publicUrl)
    {
        if (settings.RedirectChoice is RedirectChoice.Public)
        {
            var redirect = new Uri(WithTrailingSlash(publicUrl), CallbackPath);
            return new AuthorizationRedirect(redirect, redirect, RedirectCompletion.Automatic);
        }

        return IsLocal(publicUrl)
            ? Same(new Uri($"http://localhost:{publicUrl.Port}/{LocalhostCallbackPath}"), RedirectCompletion.Automatic)
            : Same(LocalhostRedirect, RedirectCompletion.PasteBack);
    }

    // openid proves the account; email only names it, and the account falls back to its subject without it. The
    // calendar scopes are the same whatever detail the flows read.
    public IReadOnlySet<string> GetRequiredScopes(ProviderSettings settings, CalendarDetail calendarDetail) =>
        GoogleScopes.CalendarScopes(CalendarAccessOf(settings)).Append(GoogleScopes.OpenId).ToFrozenSet(StringComparer.Ordinal);

    // Exactly the calendar access's scopes with openid and email, whatever an earlier grant held.
    public IReadOnlyList<string> GetRequestedScopes(ProviderSettings settings, IReadOnlySet<string> requiredScopes) =>
        [.. GoogleScopes.CalendarScopes(CalendarAccessOf(settings)), GoogleScopes.OpenId, GoogleScopes.Email];

    // access_type=offline and prompt=consent on every request, or a re-authorization brings no refresh token. No
    // include_granted_scopes, so the grant holds only what is asked, and no response_mode: the default query answer
    // carries the session and binding cookies, which a form_post would not.
    public IReadOnlyList<KeyValuePair<string, string>> GetAuthorizationParameters(ProviderSettings settings, AuthorizationRequestContext context)
    {
        List<KeyValuePair<string, string>> parameters = [new("access_type", "offline"), new("prompt", "consent")];
        if (context.StoredAccountName is { Length: > 0 } accountName)
        {
            parameters.Add(new("login_hint", accountName));
        }

        return parameters;
    }

    public IReadOnlyList<KeyValuePair<string, string>> GetTokenParameters(ProviderSettings settings, IReadOnlyList<string> requestedScopes) => [];

    public TokenResponseReading ReadTokenResponse(ProviderSettings settings, TokenResponseContext context) => GoogleTokenResponse.Read(settings, context);

    public ProviderErrorExplanation ExplainError(ProviderError providerError, ProviderErrorStage stage) => GoogleErrorCatalogue.Explain(providerError, stage);

    // Google answers for the account that signed in; a rejection means an id_token for another client, from another
    // issuer, without a subject or unreadable, never an account of the wrong organization.
    public string AccountRejectedAction => GoogleTexts.Get("AccountRejected.Action");

    // Every authorization asks access_type=offline with prompt=consent, which is what makes Google issue a new refresh
    // token, so another sign-in is the way out; nothing of the client's settings decides it.
    public string RefreshTokenMissingAction => GoogleTexts.Get("RefreshTokenMissing.Action");

    // What the owner needs to set up the OAuth client, from the same rules as the requests, so the two cannot disagree.
    public GoogleSetupFacts GetSetupFacts(Uri publicUrl)
    {
        var redirects = new[] { RedirectChoice.Public, RedirectChoice.Localhost }
            .Select(choice =>
            {
                var redirect = GetRedirect(new ProviderSettings { ClientId = "", CalendarAccess = CalendarAccess.Created, RedirectChoice = choice }, publicUrl);
                var notAllowed = choice is RedirectChoice.Public ? PublicRedirectRefusal(publicUrl) : null;
                return new GoogleRedirectFacts(choice, redirect.RegisteredUri, redirect.Completion, notAllowed is null, notAllowed);
            })
            .ToList();
        var accesses = new[] { CalendarAccess.Created, CalendarAccess.Owned }
            .Select(access => new GoogleCalendarAccessFacts(
                access,
                [.. GoogleScopes.CalendarScopes(access).Append(GoogleScopes.OpenId).Append(GoogleScopes.Email).Select(Permission)]))
            .ToList();
        return new GoogleSetupFacts(GoogleTexts.Get("ClientType"), redirects, accesses);
    }

    private static GooglePermissionFacts Permission(string scope)
    {
        var name = GoogleScopes.ShortName(scope);
        return new GooglePermissionFacts(scope, name, GoogleTexts.Get($"Permission.{name}"));
    }

    // Null when Google accepts the public redirect; otherwise why not: the cause alone.
    private static string? PublicRedirectRefusal(Uri publicUrl) =>
        GooglePublicUrl.Check(publicUrl) switch
        {
            GoogleRedirectHost.Accepted => null,
            var refusal => GoogleTexts.Format($"Redirect.{refusal}", publicUrl.IdnHost),
        };

    private string LocalhostRedirectOf(Uri publicUrl) =>
        GetRedirect(new ProviderSettings { ClientId = "", RedirectChoice = RedirectChoice.Localhost }, publicUrl).RegisteredUri.AbsoluteUri;

    private static bool IsGoogleClientId(string clientId) =>
        clientId.Length > ClientIdSuffix.Length && clientId.EndsWith(ClientIdSuffix, StringComparison.Ordinal) && !clientId.Any(char.IsWhiteSpace);

    // Throws for settings that never passed ValidateSettings.
    private static CalendarAccess CalendarAccessOf(ProviderSettings settings) =>
        settings.CalendarAccess ?? throw new ArgumentException("A Google connection has a calendar access.", nameof(settings));

    private static AuthorizationRedirect Same(Uri redirect, RedirectCompletion completion) => new(redirect, redirect, completion);

    // CretFlow itself runs at http://localhost, without a path.
    private static bool IsLocal(Uri publicUrl) =>
        publicUrl.Scheme == Uri.UriSchemeHttp && string.Equals(publicUrl.IdnHost, "localhost", StringComparison.OrdinalIgnoreCase) && publicUrl.AbsolutePath == "/";

    private static Uri WithTrailingSlash(Uri publicUrl) =>
        publicUrl.AbsoluteUri.EndsWith('/') ? publicUrl : new Uri(publicUrl.AbsoluteUri + "/");
}

// ClientType is the application type to choose in the Google Cloud console.
public sealed record GoogleSetupFacts(string ClientType, IReadOnlyList<GoogleRedirectFacts> Redirects, IReadOnlyList<GoogleCalendarAccessFacts> CalendarAccesses);

// RedirectUri is the address the owner registers under Authorized redirect URIs. NotAllowedReason says why Google
// would refuse it, with the localhost alternative; it is null when the redirect is allowed.
public sealed record GoogleRedirectFacts(RedirectChoice Choice, Uri RedirectUri, RedirectCompletion Completion, bool Allowed, string? NotAllowedReason);

// The scopes to add on the consent screen for one calendar access, with what each allows CretFlow.
public sealed record GoogleCalendarAccessFacts(CalendarAccess Access, IReadOnlyList<GooglePermissionFacts> Permissions);

public sealed record GooglePermissionFacts(string Scope, string Name, string Meaning);

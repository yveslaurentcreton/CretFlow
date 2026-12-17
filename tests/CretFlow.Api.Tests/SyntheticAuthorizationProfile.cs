using System.Collections.Frozen;
using CretFlow.Connectors.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CretFlow.Api.Tests;

// A profile for tests, registered for a provider in place of the connector's own. It refuses one client id with a
// field error, stores client ids in lower case and requires one synthetic scope; it knows no real provider. Its
// endpoints lie on a provider host, so CretFlow accepts them; the test host answers every request in memory. A test can
// point its sign-in page elsewhere.
// It reads the account from a plainly synthetic id token, "synthetic-id-token|key|name", and explains one error. A
// test can make it fail while it reads a token response.
internal sealed class SyntheticAuthorizationProfile(string providerKey) : IAuthorizationProfile
{
    public const string RefusedClientId = "refused-by-the-synthetic-profile";
    public const string RefusalMessage = "The synthetic profile refuses this client id.";
    public const string RequiredScope = "synthetic.calendar.read";
    public const string IdTokenPrefix = "synthetic-id-token";
    public const string ExplainedError = "access_denied";
    public const string Explanation = "The synthetic profile explains access_denied.";
    public const string GuideSection = "synthetic-guide-section";

    private static readonly Uri Endpoint = new("https://login.microsoftonline.com/synthetic/");

    public string ProviderKey { get; } = providerKey;

    public bool UsesPkce => true;

    public bool FailsWhileReading { get; init; }

    public Uri AuthorizationEndpoint { get; init; } = new(Endpoint, "authorize");

    public static void ReplaceProfiles(IServiceCollection services) => ReplaceProfiles(services, provider => new SyntheticAuthorizationProfile(provider));

    public static void ReplaceProfiles(IServiceCollection services, Func<string, SyntheticAuthorizationProfile> create)
    {
        services.RemoveAll<IAuthorizationProfile>();
        foreach (var provider in ProviderKeys.All)
        {
            services.AddSingleton<IAuthorizationProfile>(create(provider));
        }
    }

    public ProviderSettingsValidation ValidateSettings(ProviderSettingsCandidate candidate)
    {
        if (candidate.Settings.ClientId == RefusedClientId)
        {
            return new ProviderSettingsValidation.Invalid([new ProviderSettingsError(ProviderSettingsFields.ClientId, RefusalMessage)]);
        }

        return new ProviderSettingsValidation.Valid(candidate.Settings with { ClientId = candidate.Settings.ClientId.ToLowerInvariant() });
    }

    public AuthorizationEndpoints GetEndpoints(ProviderSettings settings) => new(AuthorizationEndpoint, new Uri(Endpoint, "token"));

    public AuthorizationRedirect GetRedirect(ProviderSettings settings, Uri publicUrl)
    {
        var redirectUri = new Uri(publicUrl, "oauth/callback");
        return new AuthorizationRedirect(redirectUri, redirectUri, RedirectCompletion.Automatic);
    }

    public IReadOnlySet<string> GetRequiredScopes(ProviderSettings settings, CalendarDetail calendarDetail) => FrozenSet.Create(StringComparer.Ordinal, RequiredScope);

    public IReadOnlyList<string> GetRequestedScopes(ProviderSettings settings, IReadOnlySet<string> requiredScopes) => [.. requiredScopes, "openid"];

    public IReadOnlyList<KeyValuePair<string, string>> GetAuthorizationParameters(ProviderSettings settings, AuthorizationRequestContext context) => [];

    public IReadOnlyList<KeyValuePair<string, string>> GetTokenParameters(ProviderSettings settings, IReadOnlyList<string> requestedScopes) => [];

    public TokenResponseReading ReadTokenResponse(ProviderSettings settings, TokenResponseContext context)
    {
        if (FailsWhileReading)
        {
            throw new InvalidOperationException("The synthetic profile fails while it reads a token response.");
        }

        var grantedScopes = context.Response.Scope?.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToFrozenSet(StringComparer.Ordinal);
        return new TokenResponseReading.Accepted(grantedScopes, Account(context.Response.IdToken), GrantLifetime: null);
    }

    public ProviderErrorExplanation ExplainError(ProviderError providerError, ProviderErrorStage stage) => providerError.Error == ExplainedError
        ? new(providerError.Error, providerError.Error, Explanation, "Sign in again and accept.", GuideSection)
        : new(providerError.Error, providerError.Error, Explanation: null, Action: null, GuideSection: null);

    public string AccountRejectedAction => "Sign in with an account the synthetic profile accepts.";

    public string RefreshTokenMissingAction => "Sign in again with the synthetic profile.";

    private static AuthorizedAccount? Account(string? idToken) =>
        idToken?.Split('|') is [IdTokenPrefix, var key, var name] ? new AuthorizedAccount(key, name) : null;
}

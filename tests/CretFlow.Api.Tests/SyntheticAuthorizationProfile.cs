using System.Collections.Frozen;
using CretFlow.Connectors.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CretFlow.Api.Tests;

// A profile for tests, registered for a provider in place of the connector's own. It refuses one client id with a
// field error, stores client ids in lower case and requires one synthetic scope; it knows no real provider.
internal sealed class SyntheticAuthorizationProfile(string providerKey) : IAuthorizationProfile
{
    public const string RefusedClientId = "refused-by-the-synthetic-profile";
    public const string RefusalMessage = "The synthetic profile refuses this client id.";
    public const string RequiredScope = "synthetic.calendar.read";

    private static readonly Uri Endpoint = new("https://login.contoso.example/");

    public string ProviderKey { get; } = providerKey;

    public bool UsesPkce => true;

    public static void ReplaceProfiles(IServiceCollection services)
    {
        services.RemoveAll<IAuthorizationProfile>();
        foreach (var provider in ProviderKeys.All)
        {
            services.AddSingleton<IAuthorizationProfile>(new SyntheticAuthorizationProfile(provider));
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

    public AuthorizationEndpoints GetEndpoints(ProviderSettings settings) => new(new Uri(Endpoint, "authorize"), new Uri(Endpoint, "token"));

    public AuthorizationRedirect GetRedirect(ProviderSettings settings, Uri publicUrl)
    {
        var redirectUri = new Uri(publicUrl, "oauth/callback");
        return new AuthorizationRedirect(redirectUri, redirectUri, RedirectCompletion.Automatic);
    }

    public IReadOnlySet<string> GetRequiredScopes(ProviderSettings settings) => FrozenSet.Create(StringComparer.Ordinal, RequiredScope);

    public IReadOnlyList<string> GetRequestedScopes(ProviderSettings settings, IReadOnlySet<string> requiredScopes) => [.. requiredScopes, "openid"];

    public IReadOnlyList<KeyValuePair<string, string>> GetAuthorizationParameters(ProviderSettings settings, AuthorizationRequestContext context) => [];

    public IReadOnlyList<KeyValuePair<string, string>> GetTokenParameters(ProviderSettings settings, IReadOnlyList<string> requestedScopes) => [];

    public TokenResponseReading ReadTokenResponse(ProviderSettings settings, TokenResponseContext context) =>
        new TokenResponseReading.Accepted(GrantedScopes: null, Account: null, GrantLifetime: null);

    public ProviderErrorExplanation ExplainError(ProviderError providerError) =>
        new(providerError.Error, providerError.Error, Explanation: null, Action: null, GuideSection: null);
}

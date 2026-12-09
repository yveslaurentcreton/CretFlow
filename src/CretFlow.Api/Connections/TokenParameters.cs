using CretFlow.Connectors.Authorization;

namespace CretFlow.Api.Connections;

internal static class TokenParameters
{
    private static readonly HashSet<string> SharedNames = new(StringComparer.Ordinal)
    {
        "grant_type", "code", "refresh_token", "redirect_uri", "code_verifier", "client_id", "client_secret",
    };

    // A profile adds parameters; it never replaces one the shared client sends.
    public static List<KeyValuePair<string, string>> WithProfileParameters(
        List<KeyValuePair<string, string>> parameters,
        IAuthorizationProfile profile,
        ProviderSettings settings,
        IReadOnlyList<string> requestedScopes)
    {
        foreach (var parameter in profile.GetTokenParameters(settings, requestedScopes))
        {
            if (SharedNames.Contains(parameter.Key))
            {
                throw new InvalidOperationException($"The profile of {profile.ProviderKey} sets the shared token parameter {parameter.Key}.");
            }

            parameters.Add(parameter);
        }

        return parameters;
    }
}

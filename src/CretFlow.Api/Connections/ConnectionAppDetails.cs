using CretFlow.Connectors.Authorization;

namespace CretFlow.Api.Connections;

// Everything the owner enters about their app registration: the settings, the client secret and its expiry date.
internal sealed record ConnectionAppDetails(ProviderSettings Settings, ProtectedCredential? ClientSecret, DateOnly? SecretExpiresOn)
{
    public SecretCheck CheckSecret(string provider) =>
        Connection.CheckSecret(provider, Settings, hasSecret: ClientSecret is not null, hasExpiry: SecretExpiresOn is not null);
}

internal enum SecretCheck
{
    Accepted,
    SecretRequired,
    SecretForbidden,
    ExpiryForbidden,
}

internal static class SecretCheckErrors
{
    public static ProviderSettingsError? ToError(this SecretCheck check) => check switch
    {
        SecretCheck.Accepted => null,
        SecretCheck.SecretRequired => new(ProviderSettingsFields.Secret, "This app registration needs a client secret."),
        SecretCheck.SecretForbidden => new(ProviderSettingsFields.Secret, "A Microsoft 365 registration of the Mobile and desktop shape has no client secret."),
        SecretCheck.ExpiryForbidden => new(ProviderSettingsFields.SecretExpiresOn, "Only a Microsoft 365 registration of the Web shape has a secret expiry date."),
        _ => throw new System.Diagnostics.UnreachableException(),
    };

    // One message per field: where the profile already explains the field, its message stands alone.
    public static List<ProviderSettingsError> WithSecretCheck(this IEnumerable<ProviderSettingsError> profileErrors, SecretCheck check)
    {
        List<ProviderSettingsError> errors = [.. profileErrors];
        if (check.ToError() is { } secretError && !errors.Exists(error => error.Field == secretError.Field))
        {
            errors.Add(secretError);
        }

        return errors;
    }

    public static Dictionary<string, string[]> ByField(this IEnumerable<ProviderSettingsError> errors) =>
        errors.GroupBy(error => error.Field).ToDictionary(group => group.Key, group => group.Select(error => error.Message).ToArray());
}

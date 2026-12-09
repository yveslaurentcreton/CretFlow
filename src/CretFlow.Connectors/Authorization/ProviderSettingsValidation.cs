namespace CretFlow.Connectors.Authorization;

// What the owner entered, with the public URL that CretFlow runs at. The secret itself never reaches a profile.
public sealed record ProviderSettingsCandidate(ProviderSettings Settings, bool HasSecret, DateOnly? SecretExpiresOn, Uri PublicUrl);

public abstract record ProviderSettingsValidation
{
    private ProviderSettingsValidation()
    {
    }

    // The settings as they are stored, for example with an id in lower case.
    public sealed record Valid(ProviderSettings Settings) : ProviderSettingsValidation;

    public sealed record Invalid(IReadOnlyList<ProviderSettingsError> Errors) : ProviderSettingsValidation;
}

// Field is the name of the field in the request, one of ProviderSettingsFields.
public sealed record ProviderSettingsError(string Field, string Message);

public static class ProviderSettingsFields
{
    public const string ClientId = "providerSettings.clientId";
    public const string TenantId = "providerSettings.tenantId";
    public const string Shape = "providerSettings.shape";
    public const string CalendarAccess = "providerSettings.calendarAccess";
    public const string RedirectChoice = "providerSettings.redirectChoice";
    public const string Secret = "secret";
    public const string SecretExpiresOn = "secretExpiresOn";
}

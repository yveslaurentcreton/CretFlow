namespace CretFlow.Connectors.Authorization;

// The app details of a connection that are not secret. TenantId and Shape belong to Microsoft 365, CalendarAccess to
// Google; the other provider's fields are null.
public sealed record ProviderSettings
{
    public required string ClientId { get; init; }

    public string? TenantId { get; init; }

    public RegistrationShape? Shape { get; init; }

    public CalendarAccess? CalendarAccess { get; init; }

    public required RedirectChoice RedirectChoice { get; init; }
}

public enum RegistrationShape
{
    Web,
    Public,
}

public enum CalendarAccess
{
    Created,
    Owned,
}

public enum RedirectChoice
{
    Public,
    Localhost,
}

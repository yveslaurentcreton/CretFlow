using CretFlow.Connectors.Authorization;

namespace CretFlow.Api.Connections;

internal sealed record CreateConnectionRequest(
    string Label,
    string Provider,
    ProviderSettingsRequest ProviderSettings,
    string? Secret,
    DateOnly? SecretExpiresOn)
{
    // The secret never reaches a log, an exception or a debugger's view.
    public override string ToString() => nameof(CreateConnectionRequest);
}

internal sealed record ProviderSettingsRequest(
    string? ClientId,
    string? TenantId,
    string? Shape,
    string? CalendarAccess,
    string? RedirectChoice)
{
    // For a request that passed its validator.
    public ProviderSettings ToSettings()
    {
        return new ProviderSettings
        {
            ClientId = ClientId!.Trim(),
            TenantId = TenantId?.Trim(),
            Shape = ConnectionApiValues.Parse<RegistrationShape>(Shape),
            CalendarAccess = ConnectionApiValues.Parse<CalendarAccess>(CalendarAccess),
            RedirectChoice = ConnectionApiValues.Parse<RedirectChoice>(RedirectChoice)!.Value,
        };
    }
}

internal sealed record RenameConnectionRequest(string Label);

internal sealed record ReplaceConnectionSecretRequest(string? Secret, DateOnly? SecretExpiresOn)
{
    // The secret never reaches a log, an exception or a debugger's view.
    public override string ToString() => nameof(ReplaceConnectionSecretRequest);
}

internal sealed record CompletePastedAuthorizationRequest(string? Address)
{
    // The address carries the provider's code and the state: never in a log, an exception or a debugger's view.
    public override string ToString() => nameof(CompletePastedAuthorizationRequest);
}

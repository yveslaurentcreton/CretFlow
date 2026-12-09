using CretFlow.Connectors.Authorization;
using FluentValidation;

namespace CretFlow.Api.Connections;

// The shape of the requests. Whether the values are right for the provider is the profile's check, and whether a
// secret belongs to the registration is the connection's rule.
internal sealed class CreateConnectionRequestValidator : AbstractValidator<CreateConnectionRequest>
{
    public CreateConnectionRequestValidator()
    {
        RuleFor(request => request.Label).MustBeALabel();
        RuleFor(request => request.Provider)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(provider => ProviderKeys.All.Contains(provider))
            .WithMessage($"Choose {string.Join(" or ", ProviderKeys.All)}.");
        RuleFor(request => request.ProviderSettings).NotNull();
        RuleFor(request => request.ProviderSettings)
            .SetValidator(request => new ProviderSettingsRequestValidator(request.Provider))
            .When(request => ProviderKeys.All.Contains(request.Provider));
        RuleFor(request => request.Secret).MustBeASecret().When(request => request.Secret is not null);
    }
}

internal sealed class ProviderSettingsRequestValidator : AbstractValidator<ProviderSettingsRequest>
{
    public ProviderSettingsRequestValidator(string provider)
    {
        RuleFor(settings => settings.ClientId).NotEmpty().MaximumLength(ConnectionColumns.ClientIdMaximumLength);
        RuleFor(settings => settings.RedirectChoice).Must(ConnectionApiValues.IsValid<RedirectChoice>).WithMessage(ConnectionValidationRules.ChooseOneOf<RedirectChoice>());
        if (provider == ProviderKeys.Microsoft365)
        {
            RuleFor(settings => settings.TenantId).NotEmpty().MaximumLength(ConnectionColumns.TenantIdMaximumLength);
            RuleFor(settings => settings.Shape).Must(ConnectionApiValues.IsValid<RegistrationShape>).WithMessage(ConnectionValidationRules.ChooseOneOf<RegistrationShape>());
            RuleFor(settings => settings.CalendarAccess).Null().WithMessage("Only a Google connection has a calendar access.");
        }
        else
        {
            RuleFor(settings => settings.CalendarAccess).Must(ConnectionApiValues.IsValid<CalendarAccess>).WithMessage(ConnectionValidationRules.ChooseOneOf<CalendarAccess>());
            RuleFor(settings => settings.TenantId).Null().WithMessage("Only a Microsoft 365 connection has a tenant id.");
            RuleFor(settings => settings.Shape).Null().WithMessage("Only a Microsoft 365 connection has a registration shape.");
        }
    }
}

internal sealed class RenameConnectionRequestValidator : AbstractValidator<RenameConnectionRequest>
{
    public RenameConnectionRequestValidator()
    {
        RuleFor(request => request.Label).MustBeALabel();
    }
}

internal sealed class ReplaceConnectionSecretRequestValidator : AbstractValidator<ReplaceConnectionSecretRequest>
{
    public ReplaceConnectionSecretRequestValidator()
    {
        RuleFor(request => request.Secret).MustBeASecret();
    }
}

internal sealed class CompletePastedAuthorizationRequestValidator : AbstractValidator<CompletePastedAuthorizationRequest>
{
    public CompletePastedAuthorizationRequestValidator()
    {
        RuleFor(request => request.Address)
            .Must(address => address is not null && address.AsSpan().Trim().Length <= PastedAddress.MaximumLength)
            .WithMessage($"Paste the address from the browser's address bar, at most {PastedAddress.MaximumLength} characters.");
    }
}

internal static class ConnectionValidationRules
{
    public const int SecretMaximumLength = 512;

    public static IRuleBuilderOptions<T, string> MustBeALabel<T>(this IRuleBuilder<T, string> rule) =>
        rule.Must(label => label?.Trim().Length is >= 1 and <= Connection.LabelMaximumLength)
            .WithMessage($"A label has 1 to {Connection.LabelMaximumLength} characters.");

    // The message never repeats the value.
    public static IRuleBuilderOptions<T, string?> MustBeASecret<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(secret => secret?.Trim().Length is >= 1 and <= SecretMaximumLength)
            .WithMessage($"A client secret has 1 to {SecretMaximumLength} characters.");

    public static string ChooseOneOf<TEnum>()
        where TEnum : struct, Enum => $"Choose {ConnectionApiValues.Allowed<TEnum>()}.";
}

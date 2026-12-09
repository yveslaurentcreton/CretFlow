using FluentValidation;

namespace CretFlow.Api.Access;

internal sealed class SetUpOwnerRequestValidator : AbstractValidator<SetUpOwnerRequest>
{
    public SetUpOwnerRequestValidator()
    {
        RuleFor(request => request.DisplayName).NotEmpty().MaximumLength(OwnerUser.DisplayNameMaximumLength);
        RuleFor(request => request.UserName).NotEmpty().MaximumLength(OwnerUser.UserNameMaximumLength);
        RuleFor(request => request.Password).NotEmpty().MinimumLength(OwnerUser.PasswordMinimumLength);
    }
}

internal sealed class SignInRequestValidator : AbstractValidator<SignInRequest>
{
    public SignInRequestValidator()
    {
        RuleFor(request => request.UserName).NotEmpty().MaximumLength(OwnerUser.UserNameMaximumLength);
        RuleFor(request => request.Password).NotEmpty();
    }
}

internal sealed class ChangePasswordRequestValidator : AbstractValidator<ChangePasswordRequest>
{
    public ChangePasswordRequestValidator()
    {
        RuleFor(request => request.CurrentPassword).NotEmpty();
        RuleFor(request => request.NewPassword).NotEmpty().MinimumLength(OwnerUser.PasswordMinimumLength);
    }
}

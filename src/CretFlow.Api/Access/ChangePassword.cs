using Microsoft.AspNetCore.Identity;

namespace CretFlow.Api.Access;

internal sealed partial class ChangePassword(OwnerUserManager userManager, SignInManager<OwnerUser> signInManager, ILogger<ChangePassword> logger)
{
    private const string PasswordMismatchCode = nameof(IdentityErrorDescriber.PasswordMismatch);

    private readonly OwnerUserManager _userManager = userManager;
    private readonly SignInManager<OwnerUser> _signInManager = signInManager;
    private readonly ILogger<ChangePassword> _logger = logger;

    public async Task<ChangePasswordOutcome> ExecuteAsync(string ownerId, ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var owner = await _userManager.FindByIdAsync(ownerId);
        if (owner is null)
        {
            return new ChangePasswordOutcome.OwnerGone();
        }

        // A new security stamp comes with the new password, which ends every other session at its next request.
        var changed = await _userManager.ChangePasswordAsync(owner, request.CurrentPassword, request.NewPassword);
        if (changed.Errors.Any(error => error.Code == PasswordMismatchCode))
        {
            return new ChangePasswordOutcome.WrongCurrentPassword();
        }

        if (!changed.Succeeded)
        {
            return new ChangePasswordOutcome.Rejected(IdentityErrors.ByField(changed, passwordField: "newPassword"));
        }

        await _signInManager.RefreshSignInAsync(owner);
        LogPasswordChanged(_logger);
        return new ChangePasswordOutcome.Changed();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The owner changed the password; other sessions end")]
    private static partial void LogPasswordChanged(ILogger logger);
}

internal sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

internal abstract record ChangePasswordOutcome
{
    private ChangePasswordOutcome()
    {
    }

    public sealed record Changed : ChangePasswordOutcome;

    public sealed record WrongCurrentPassword : ChangePasswordOutcome;

    public sealed record OwnerGone : ChangePasswordOutcome;

    public sealed record Rejected(IReadOnlyDictionary<string, string[]> Errors) : ChangePasswordOutcome;
}

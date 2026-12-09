using Microsoft.AspNetCore.Identity;

namespace CretFlow.Api.Access;

// A wrong current password counts towards the lockout like a failed sign-in, and during the lockout the change is
// refused, so a taken-over session cannot guess the password without limit.
internal sealed partial class ChangePassword(
    OwnerUserManager userManager,
    SignInManager<OwnerUser> signInManager,
    OwnerAccountGate gate,
    ILogger<ChangePassword> logger)
{
    private const string PasswordMismatchCode = nameof(IdentityErrorDescriber.PasswordMismatch);

    private readonly OwnerUserManager _userManager = userManager;
    private readonly SignInManager<OwnerUser> _signInManager = signInManager;
    private readonly OwnerAccountGate _gate = gate;
    private readonly ILogger<ChangePassword> _logger = logger;

    public Task<ChangePasswordOutcome> ExecuteAsync(string ownerId, ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _gate.RunAsync(() => ChangeAsync(ownerId, request), cancellationToken);
    }

    private async Task<ChangePasswordOutcome> ChangeAsync(string ownerId, ChangePasswordRequest request)
    {
        var owner = await _userManager.FindByIdAsync(ownerId);
        if (owner is null)
        {
            return new ChangePasswordOutcome.OwnerGone();
        }

        if (await _userManager.LockedUntilAsync(owner) is { } lockedUntil)
        {
            return new ChangePasswordOutcome.LockedOut(lockedUntil);
        }

        // A new security stamp comes with the new password, which ends every other session at its next request.
        var changed = await _userManager.ChangePasswordAsync(owner, request.CurrentPassword, request.NewPassword);
        if (changed.Errors.Any(error => error.Code == PasswordMismatchCode))
        {
            await _userManager.AccessFailedAsync(owner);
            LogWrongCurrentPassword(_logger);
            return await _userManager.LockedUntilAsync(owner) is { } lockedNow
                ? new ChangePasswordOutcome.LockedOut(lockedNow)
                : new ChangePasswordOutcome.WrongCurrentPassword();
        }

        if (!changed.Succeeded)
        {
            return new ChangePasswordOutcome.Rejected(IdentityErrors.ByField(changed, passwordField: "newPassword"));
        }

        await _userManager.ResetAccessFailedCountAsync(owner);
        await _signInManager.RefreshSignInAsync(owner);
        LogPasswordChanged(_logger);
        return new ChangePasswordOutcome.Changed();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The owner changed the password; other sessions end")]
    private static partial void LogPasswordChanged(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A password change was rejected because the current password was wrong")]
    private static partial void LogWrongCurrentPassword(ILogger logger);
}

internal sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword)
{
    // The passwords never reach a log, an exception or a debugger's view.
    public override string ToString() => nameof(ChangePasswordRequest);
}

internal abstract record ChangePasswordOutcome
{
    private ChangePasswordOutcome()
    {
    }

    public sealed record Changed : ChangePasswordOutcome;

    public sealed record WrongCurrentPassword : ChangePasswordOutcome;

    public sealed record LockedOut(DateTimeOffset Until) : ChangePasswordOutcome;

    public sealed record OwnerGone : ChangePasswordOutcome;

    public sealed record Rejected(IReadOnlyDictionary<string, string[]> Errors) : ChangePasswordOutcome;
}

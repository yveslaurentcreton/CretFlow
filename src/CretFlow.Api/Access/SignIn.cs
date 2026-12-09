using Microsoft.AspNetCore.Identity;

namespace CretFlow.Api.Access;

internal sealed partial class SignIn(OwnerUserManager userManager, SignInManager<OwnerUser> signInManager, ILogger<SignIn> logger)
{
    private readonly OwnerUserManager _userManager = userManager;
    private readonly SignInManager<OwnerUser> _signInManager = signInManager;
    private readonly ILogger<SignIn> _logger = logger;

    public async Task<SignInOutcome> ExecuteAsync(SignInRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var owner = await _userManager.FindByNameAsync(request.UserName.Trim());
        if (owner is null)
        {
            LogSignInRejected(_logger);
            return new SignInOutcome.Rejected();
        }

        var result = await _signInManager.PasswordSignInAsync(owner, request.Password, request.KeepSignedIn, lockoutOnFailure: true);
        if (result.Succeeded)
        {
            return new SignInOutcome.SignedIn();
        }

        if (result.IsLockedOut)
        {
            var lockedUntil = await _userManager.GetLockoutEndDateAsync(owner);
            LogSignInLockedOut(_logger);
            return new SignInOutcome.LockedOut(lockedUntil ?? DateTimeOffset.MaxValue);
        }

        LogSignInRejected(_logger);
        return new SignInOutcome.Rejected();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A sign-in was rejected")]
    private static partial void LogSignInRejected(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A sign-in was refused because the owner account is locked")]
    private static partial void LogSignInLockedOut(ILogger logger);
}

internal sealed record SignInRequest(string UserName, string Password, bool KeepSignedIn);

internal abstract record SignInOutcome
{
    private SignInOutcome()
    {
    }

    public sealed record SignedIn : SignInOutcome;

    public sealed record Rejected : SignInOutcome;

    public sealed record LockedOut(DateTimeOffset Until) : SignInOutcome;
}

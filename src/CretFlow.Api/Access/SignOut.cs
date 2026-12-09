using System.Security.Claims;
using Microsoft.AspNetCore.Identity;

namespace CretFlow.Api.Access;

// Signing out renews the security stamp, so every session of the owner ends, on every device, and a copied cookie
// stops working as well.
internal sealed partial class SignOut(
    OwnerUserManager userManager,
    SignInManager<OwnerUser> signInManager,
    OwnerAccountGate gate,
    ILogger<SignOut> logger)
{
    private readonly OwnerUserManager _userManager = userManager;
    private readonly SignInManager<OwnerUser> _signInManager = signInManager;
    private readonly OwnerAccountGate _gate = gate;
    private readonly ILogger<SignOut> _logger = logger;

    public Task ExecuteAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _gate.RunAsync(() => SignOutAsync(user), cancellationToken);
    }

    private async Task<bool> SignOutAsync(ClaimsPrincipal user)
    {
        if (await _userManager.GetUserAsync(user) is { } owner)
        {
            await _userManager.UpdateSecurityStampAsync(owner);
            LogSessionsEnded(_logger);
        }

        await _signInManager.SignOutAsync();
        return true;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The owner signed out; every session has ended")]
    private static partial void LogSessionsEnded(ILogger logger);
}

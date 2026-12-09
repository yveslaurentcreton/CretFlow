using System.Security.Claims;
using Microsoft.AspNetCore.Identity;

namespace CretFlow.Api.Access;

// CretFlow has one account, so a sign-in is always an attempt on the owner, whatever user name it gives: the
// password is checked against the owner's hash for every name, a failure counts towards the owner's lockout, and
// during the lockout every attempt gets the same answer. Nothing in the answer or the work tells a name apart.
internal sealed partial class SignIn(
    OwnerUserManager userManager,
    SignInManager<OwnerUser> signInManager,
    OwnerAccountGate gate,
    ILogger<SignIn> logger)
{
    // Identity's own password sign-in adds the same claim.
    private const string AuthenticationMethodClaim = "amr";
    private const string PasswordAuthenticationMethod = "pwd";

    private readonly OwnerUserManager _userManager = userManager;
    private readonly SignInManager<OwnerUser> _signInManager = signInManager;
    private readonly OwnerAccountGate _gate = gate;
    private readonly ILogger<SignIn> _logger = logger;

    public Task<SignInOutcome> ExecuteAsync(SignInRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _gate.RunAsync(() => SignInAsync(request), cancellationToken);
    }

    private async Task<SignInOutcome> SignInAsync(SignInRequest request)
    {
        var owner = await _userManager.FindOwnerAsync();
        if (owner is null)
        {
            _userManager.HashWithoutOwner(request.Password);
            LogSignInRejected(_logger);
            return new SignInOutcome.Rejected();
        }

        if (await _userManager.LockedUntilAsync(owner) is { } lockedUntil)
        {
            LogSignInLockedOut(_logger);
            return new SignInOutcome.LockedOut(lockedUntil);
        }

        var passwordMatches = await _userManager.CheckPasswordAsync(owner, request.Password);
        if (passwordMatches && _userManager.IsOwnerUserName(owner, request.UserName))
        {
            await _userManager.ResetAccessFailedCountAsync(owner);
            await _signInManager.SignInWithClaimsAsync(owner, request.KeepSignedIn, [new Claim(AuthenticationMethodClaim, PasswordAuthenticationMethod)]);
            return new SignInOutcome.SignedIn();
        }

        await _userManager.AccessFailedAsync(owner);
        if (await _userManager.LockedUntilAsync(owner) is { } lockedNow)
        {
            LogSignInLockedOut(_logger);
            return new SignInOutcome.LockedOut(lockedNow);
        }

        LogSignInRejected(_logger);
        return new SignInOutcome.Rejected();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A sign-in was rejected")]
    private static partial void LogSignInRejected(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A sign-in was refused because the owner account is locked")]
    private static partial void LogSignInLockedOut(ILogger logger);
}

internal sealed record SignInRequest(string UserName, string Password, bool KeepSignedIn)
{
    // The password never reaches a log, an exception or a debugger's view.
    public override string ToString() => nameof(SignInRequest);
}

internal abstract record SignInOutcome
{
    private SignInOutcome()
    {
    }

    public sealed record SignedIn : SignInOutcome;

    public sealed record Rejected : SignInOutcome;

    public sealed record LockedOut(DateTimeOffset Until) : SignInOutcome;
}

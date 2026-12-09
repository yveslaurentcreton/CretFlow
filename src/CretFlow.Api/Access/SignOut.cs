using Microsoft.AspNetCore.Identity;

namespace CretFlow.Api.Access;

internal sealed class SignOut(SignInManager<OwnerUser> signInManager)
{
    private readonly SignInManager<OwnerUser> _signInManager = signInManager;

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _signInManager.SignOutAsync();
    }
}

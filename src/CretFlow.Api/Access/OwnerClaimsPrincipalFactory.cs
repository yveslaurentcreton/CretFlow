using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace CretFlow.Api.Access;

internal sealed class OwnerClaimsPrincipalFactory(UserManager<OwnerUser> userManager, IOptions<IdentityOptions> optionsAccessor)
    : UserClaimsPrincipalFactory<OwnerUser>(userManager, optionsAccessor)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(OwnerUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(OwnerClaimTypes.DisplayName, user.DisplayName));
        return identity;
    }
}

using Microsoft.AspNetCore.Identity;

namespace CretFlow.Api.Access;

// Identity's stores set the properties of a user, so they have setters.
internal sealed class OwnerUser : IdentityUser
{
    // Every owner gets this id, so the primary key lets only one account exist, also when two setups race.
    public const string TheOwnerId = "owner";

    public const int DisplayNameMaximumLength = 100;

    public const int UserNameMaximumLength = 256;

    public const int PasswordMinimumLength = 12;

    public string DisplayName { get; set; } = "";
}

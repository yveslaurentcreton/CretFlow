using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace CretFlow.Api.Access;

// Identity's lockout reads the system clock; this manager reads the application's TimeProvider instead, so the
// lockout window follows the same clock as everything else.
internal sealed class OwnerUserManager(
    IUserStore<OwnerUser> store,
    IOptions<IdentityOptions> optionsAccessor,
    IPasswordHasher<OwnerUser> passwordHasher,
    IEnumerable<IUserValidator<OwnerUser>> userValidators,
    IEnumerable<IPasswordValidator<OwnerUser>> passwordValidators,
    ILookupNormalizer keyNormalizer,
    IdentityErrorDescriber errors,
    IServiceProvider services,
    ILogger<UserManager<OwnerUser>> logger,
    TimeProvider timeProvider)
    : UserManager<OwnerUser>(store, optionsAccessor, passwordHasher, userValidators, passwordValidators, keyNormalizer, errors, services, logger)
{
    private readonly TimeProvider _timeProvider = timeProvider;

    public Task<OwnerUser?> FindOwnerAsync() => FindByIdAsync(OwnerUser.TheOwnerId);

    // The user name compared as Identity stores it, so a sign-in accepts what the owner typed at setup.
    public bool IsOwnerUserName(OwnerUser owner, string userName) =>
        string.Equals(NormalizeName(userName.Trim()), owner.NormalizedUserName, StringComparison.Ordinal);

    // The end of the lockout while the account is locked; null otherwise.
    public async Task<DateTimeOffset?> LockedUntilAsync(OwnerUser owner) =>
        await IsLockedOutAsync(owner) ? await GetLockoutEndDateAsync(owner) ?? DateTimeOffset.MaxValue : null;

    // The hashing work of a password check, for a sign-in before any owner exists.
    public void HashWithoutOwner(string password)
    {
        ThrowIfDisposed();
        _ = PasswordHasher.HashPassword(new OwnerUser(), password);
    }

    public override async Task<bool> IsLockedOutAsync(OwnerUser user)
    {
        ThrowIfDisposed();
        var lockout = LockoutStore();
        if (!await lockout.GetLockoutEnabledAsync(user, CancellationToken))
        {
            return false;
        }

        var lockoutEnd = await lockout.GetLockoutEndDateAsync(user, CancellationToken);
        return lockoutEnd >= _timeProvider.GetUtcNow();
    }

    public override async Task<IdentityResult> AccessFailedAsync(OwnerUser user)
    {
        ThrowIfDisposed();
        var lockout = LockoutStore();
        var failedAttempts = await lockout.IncrementAccessFailedCountAsync(user, CancellationToken);
        if (failedAttempts >= Options.Lockout.MaxFailedAccessAttempts)
        {
            await lockout.SetLockoutEndDateAsync(user, _timeProvider.GetUtcNow().Add(Options.Lockout.DefaultLockoutTimeSpan), CancellationToken);
            await lockout.ResetAccessFailedCountAsync(user, CancellationToken);
        }

        return await UpdateUserAsync(user);
    }

    // For the reset-password command: no current password and no token, because only someone with access to the
    // container can run it. A new security stamp ends every session; the lockout ends as well.
    public async Task<IdentityResult> ReplacePasswordAsync(OwnerUser user, string newPassword)
    {
        ThrowIfDisposed();
        var replaced = await UpdatePasswordHash(user, newPassword, validatePassword: true);
        if (!replaced.Succeeded)
        {
            return replaced;
        }

        var lockout = LockoutStore();
        await lockout.ResetAccessFailedCountAsync(user, CancellationToken);
        await lockout.SetLockoutEndDateAsync(user, lockoutEnd: null, CancellationToken);
        return await UpdateUserAsync(user);
    }

    private IUserLockoutStore<OwnerUser> LockoutStore() => (IUserLockoutStore<OwnerUser>)Store;
}

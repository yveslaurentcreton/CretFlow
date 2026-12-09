using CretFlow.Api.Access;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests;

// Identity's own hasher, counting how often a password is checked and how many checks ran at the same time. Tests
// prove equal work and serialized checks by these counts, never by measuring time.
internal sealed class PasswordHasherProbe : IPasswordHasher<OwnerUser>
{
    private readonly PasswordHasher<OwnerUser> _hasher = new();
    private int _verifications;
    private int _running;
    private int _mostAtOnce;

    public int Verifications => Volatile.Read(ref _verifications);

    public int MostAtOnce => Volatile.Read(ref _mostAtOnce);

    public static CretFlowApplication Install(CretFlowApplication application, PasswordHasherProbe probe) =>
        application.WithServices(services => services.AddSingleton<IPasswordHasher<OwnerUser>>(probe));

    public string HashPassword(OwnerUser user, string password) => _hasher.HashPassword(user, password);

    public PasswordVerificationResult VerifyHashedPassword(OwnerUser user, string hashedPassword, string providedPassword)
    {
        Interlocked.Increment(ref _verifications);
        var running = Interlocked.Increment(ref _running);
        int most;
        while (running > (most = Volatile.Read(ref _mostAtOnce)) && Interlocked.CompareExchange(ref _mostAtOnce, running, most) != most)
        {
        }

        try
        {
            return _hasher.VerifyHashedPassword(user, hashedPassword, providedPassword);
        }
        finally
        {
            Interlocked.Decrement(ref _running);
        }
    }
}

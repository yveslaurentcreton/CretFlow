using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace CretFlow.Api.Connections;

// One purpose per kind of value, so a value protected as one kind never decrypts as another.
internal sealed class DataProtectionCredentialProtector(IDataProtectionProvider dataProtectionProvider) : ICredentialProtector
{
    public const string RefreshTokenPurpose = "CretFlow.Connections.RefreshToken";
    public const string ClientSecretPurpose = "CretFlow.Connections.ClientSecret";
    public const string PkceVerifierPurpose = "CretFlow.Connections.PkceVerifier";

    private readonly IDataProtector _refreshTokens = dataProtectionProvider.CreateProtector(RefreshTokenPurpose);
    private readonly IDataProtector _clientSecrets = dataProtectionProvider.CreateProtector(ClientSecretPurpose);
    private readonly IDataProtector _pkceVerifiers = dataProtectionProvider.CreateProtector(PkceVerifierPurpose);

    public ProtectedCredential Protect(CredentialKind kind, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        return new ProtectedCredential(Protector(kind).Protect(value));
    }

    public CredentialUnprotection Unprotect(CredentialKind kind, ProtectedCredential protectedValue)
    {
        try
        {
            return new CredentialUnprotection.Unprotected(Protector(kind).Unprotect(protectedValue.Value));
        }
        catch (CryptographicException)
        {
            return new CredentialUnprotection.Undecryptable();
        }
        catch (FormatException)
        {
            return new CredentialUnprotection.Undecryptable();
        }
    }

    private IDataProtector Protector(CredentialKind kind) => kind switch
    {
        CredentialKind.RefreshToken => _refreshTokens,
        CredentialKind.ClientSecret => _clientSecrets,
        CredentialKind.PkceVerifier => _pkceVerifiers,
        _ => throw new System.Diagnostics.UnreachableException(),
    };
}

namespace CretFlow.Api.Connections;

// The token vault: refresh tokens, client secrets and PKCE verifiers are stored only in protected form.
internal interface ICredentialProtector
{
    ProtectedCredential Protect(CredentialKind kind, string value);

    CredentialUnprotection Unprotect(CredentialKind kind, ProtectedCredential protectedValue);
}

internal enum CredentialKind
{
    RefreshToken,
    ClientSecret,
    PkceVerifier,
}

// The stored, encrypted form. A type of its own, so plain text cannot be stored where a protected value belongs.
internal readonly record struct ProtectedCredential(string Value)
{
    public override string ToString() => nameof(ProtectedCredential);
}

internal abstract record CredentialUnprotection
{
    private CredentialUnprotection()
    {
    }

    public sealed record Unprotected(string Value) : CredentialUnprotection
    {
        public override string ToString() => nameof(Unprotected);
    }

    // The key ring cannot decrypt the value: the key is missing, or the value was changed.
    public sealed record Undecryptable : CredentialUnprotection;
}

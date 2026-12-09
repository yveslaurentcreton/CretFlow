using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace CretFlow.Api.Connections;

// The random values of an authorization request: state, PKCE verifier and browser binding, each 256 bits written
// as 43 base64url characters, which RFC 7636 allows for a verifier.
internal static class OAuthValues
{
    private const int RandomByteCount = 32;

    public static string NewRandomValue() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(RandomByteCount));

    // The S256 method of RFC 7636: BASE64URL(SHA-256(ASCII(verifier))).
    public static string CodeChallenge(string verifier) => Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
}

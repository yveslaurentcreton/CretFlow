using System.Buffers.Text;
using System.Text;
using System.Text.Json;

namespace CretFlow.Connectors.Tests;

// An id_token in the shape Microsoft's or Google's token endpoint returns, built at run time from sample values: a
// header with alg none, the claims as base64url JSON and a plainly synthetic signature part. No token is written in a
// source file.
internal static class SyntheticIdToken
{
    public const string Signature = "synthetic-signature";

    public static string Microsoft(string tenantId, string objectId, string audience, string? preferredUsername, string? name = null)
    {
        var claims = new Dictionary<string, object?>
        {
            ["aud"] = audience,
            ["iss"] = $"https://login.microsoftonline.com/{tenantId}/v2.0",
            ["tid"] = tenantId,
            ["oid"] = objectId,
            ["ver"] = "2.0",
        };
        if (preferredUsername is not null)
        {
            claims["preferred_username"] = preferredUsername;
        }

        if (name is not null)
        {
            claims["name"] = name;
        }

        return WithPayload(JsonSerializer.Serialize(claims));
    }

    public const string GoogleIssuer = "https://accounts.google.com";

    public static string Google(string subject, string audience, string? email, string issuer = GoogleIssuer)
    {
        var claims = new Dictionary<string, object?>
        {
            ["iss"] = issuer,
            ["aud"] = audience,
            ["azp"] = audience,
            ["sub"] = subject,
        };
        if (email is not null)
        {
            claims["email"] = email;
            claims["email_verified"] = true;
        }

        return WithPayload(JsonSerializer.Serialize(claims));
    }

    // Any payload, also one that is no JSON object at all.
    public static string WithPayload(string payload) => WithPayload(Encoding.UTF8.GetBytes(payload));

    public static string WithPayload(byte[] payload) =>
        $"{Base64Url.EncodeToString(Encoding.UTF8.GetBytes("""{"alg":"none","typ":"JWT"}"""))}.{Base64Url.EncodeToString(payload)}.{Signature}";

    // The base64url part that carries the claims, to search logs and messages for.
    public static string PayloadPart(string idToken) => idToken.Split('.')[1];
}

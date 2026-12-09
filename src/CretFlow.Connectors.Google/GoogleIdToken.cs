using System.Buffers.Text;
using System.Text.Json;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Connectors.Google;

// Reads the account from the payload of an id_token. The signature is not checked: the token comes straight from
// Google's token endpoint over TLS, which Google's OpenID Connect guide names as sufficient. The account is the
// subject (sub), never the e-mail address; aud must be the client id and iss Google. Reading never throws, and a
// rejection quotes nothing of the token.
internal static class GoogleIdToken
{
    // Far above any id_token Google issues; a longer value is not read at all.
    private const int MaximumLength = 16 * 1024;
    private const int MaximumSubjectLength = 255;
    private const int MaximumEmailLength = 320;

    private static readonly string[] Issuers = ["https://accounts.google.com", "accounts.google.com"];

    public static AccountReading Read(string idToken, ProviderSettings settings)
    {
        if (Payload(idToken) is not { } payload)
        {
            return new AccountReading.Rejected("The id_token of the answer could not be read.");
        }

        if (StringClaim(payload, "aud") is not { } audience || !string.Equals(audience, settings.ClientId, StringComparison.Ordinal))
        {
            return new AccountReading.Rejected("The id_token was issued for another client than this connection's client id.");
        }

        if (StringClaim(payload, "iss") is not { } issuer || !Issuers.Contains(issuer, StringComparer.Ordinal))
        {
            return new AccountReading.Rejected("The id_token was not issued by Google.");
        }

        if (StringClaim(payload, "sub") is not { Length: <= MaximumSubjectLength } subject)
        {
            return new AccountReading.Rejected("The id_token names no account subject.");
        }

        var name = StringClaim(payload, "email") is { Length: <= MaximumEmailLength } email ? email : subject;
        return new AccountReading.Read(new AuthorizedAccount(subject, name));
    }

    private static JsonElement? Payload(string idToken)
    {
        if (idToken.Length > MaximumLength || idToken.Split('.') is not [_, var encodedPayload, _])
        {
            return null;
        }

        // DecodeFromChars throws for a character outside the alphabet; IsValid does not.
        if (!Base64Url.IsValid(encodedPayload))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(Base64Url.DecodeFromChars(encodedPayload));
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? StringClaim(JsonElement payload, string name) =>
        payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;
}

internal abstract record AccountReading
{
    private AccountReading()
    {
    }

    public sealed record Read(AuthorizedAccount Account) : AccountReading;

    // Detail says what did not match, for the owner; never a token or a claim.
    public sealed record Rejected(string Detail) : AccountReading;
}

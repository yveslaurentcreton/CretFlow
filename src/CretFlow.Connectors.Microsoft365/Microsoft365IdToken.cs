using System.Buffers.Text;
using System.Text.Json;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Connectors.Microsoft365;

// Reads the account from the payload of an id_token. The signature is not checked: the token comes straight from
// the tenant's token endpoint over TLS, and nothing but the account check trusts it. The account is the tenant (tid)
// with the object id (oid), never a name or an e-mail address; aud must be the client id and tid the connection's
// tenant. Reading never throws, and a rejection quotes nothing of the token but the tenant that answered.
internal static class Microsoft365IdToken
{
    // Far above any id_token Microsoft issues; a longer value is not read at all.
    private const int MaximumLength = 16 * 1024;

    public static AccountReading Read(string idToken, ProviderSettings settings)
    {
        if (Payload(idToken) is not { } payload)
        {
            return new AccountReading.Rejected("The id_token of the answer could not be read.");
        }

        if (!Guid.TryParse(settings.ClientId, out var clientId) || GuidClaim(payload, "aud") != clientId)
        {
            return new AccountReading.Rejected("The id_token was issued for another application than this connection's client id.");
        }

        if (GuidClaim(payload, "tid") is not { } tenantId)
        {
            return new AccountReading.Rejected("The id_token names no tenant.");
        }

        if (!Guid.TryParse(settings.TenantId, out var expectedTenantId) || tenantId != expectedTenantId)
        {
            return new AccountReading.Rejected($"The tenant {tenantId:D} answered, not the tenant {expectedTenantId:D} of this connection.");
        }

        if (GuidClaim(payload, "oid") is not { } objectId)
        {
            return new AccountReading.Rejected("The id_token names no account object id.");
        }

        var name = StringClaim(payload, "preferred_username") ?? StringClaim(payload, "name") ?? objectId.ToString("D");
        return new AccountReading.Read(new AuthorizedAccount($"{tenantId:D}/{objectId:D}", name));
    }

    private static JsonElement? Payload(string idToken)
    {
        if (idToken.Length > MaximumLength || idToken.Split('.') is not [_, var encodedPayload, _])
        {
            return null;
        }

        // TryDecodeFromChars throws for a character outside the alphabet; IsValid does not.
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

    private static Guid? GuidClaim(JsonElement payload, string name) =>
        StringClaim(payload, name) is { } text && Guid.TryParseExact(text, "D", out var guid) && guid != Guid.Empty ? guid : null;
}

internal abstract record AccountReading
{
    private AccountReading()
    {
    }

    public sealed record Read(AuthorizedAccount Account) : AccountReading;

    // Detail says what did not match, for the owner; never a token or a claim other than the tenant.
    public sealed record Rejected(string Detail) : AccountReading;
}

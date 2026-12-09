using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Serialization;
using CretFlow.Connectors.Authorization;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CretFlow.Api.Connections;

internal static class ConnectionColumns
{
    public const int ProviderMaximumLength = 32;
    public const int ClientIdMaximumLength = 200;
    public const int TenantIdMaximumLength = 100;
    public const int AccountKeyMaximumLength = 200;
    public const int AccountNameMaximumLength = 320;
    public const int ProviderCodeMaximumLength = 100;
    public const int EnumMaximumLength = 32;

    private static readonly JsonSerializerOptions SettingsJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static ValueConverter<ProtectedCredential, string> ProtectedCredential { get; } =
        new(credential => credential.Value, value => new ProtectedCredential(value));

    // OAuth scopes are tokens without spaces, so a space separates them in the column, as in the protocol.
    public static ValueConverter<IReadOnlySet<string>, string> Scopes { get; } =
        new(scopes => string.Join(' ', scopes.Order(StringComparer.Ordinal)), value => ParseScopes(value));

    public static ValueConverter<IReadOnlySet<string>?, string> OptionalScopes { get; } =
        new(scopes => string.Join(' ', scopes!.Order(StringComparer.Ordinal)), value => ParseScopes(value));

    public static ValueComparer<IReadOnlySet<string>?> ScopesComparer { get; } = new(
        (left, right) => left == null ? right == null : right != null && left.SetEquals(right),
        scopes => scopes == null ? 0 : scopes.Count,
        scopes => scopes == null ? null : scopes.ToFrozenSet(StringComparer.Ordinal));

    public static ValueConverter<IReadOnlyList<long>, string> ErrorCodes { get; } =
        new(codes => string.Join(' ', codes.Select(code => code.ToString(System.Globalization.CultureInfo.InvariantCulture))), value => value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(code => long.Parse(code, System.Globalization.CultureInfo.InvariantCulture)).ToList());

    public static ValueComparer<IReadOnlyList<long>> ErrorCodesComparer { get; } = new(
        (left, right) => left!.SequenceEqual(right!),
        codes => codes.Count,
        codes => codes.ToList());

    public static ValueConverter<ProviderSettings?, string> OptionalSettings { get; } =
        new(settings => JsonSerializer.Serialize(settings, SettingsJson), value => JsonSerializer.Deserialize<ProviderSettings>(value, SettingsJson));

    private static FrozenSet<string> ParseScopes(string value) =>
        value.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToFrozenSet(StringComparer.Ordinal);
}

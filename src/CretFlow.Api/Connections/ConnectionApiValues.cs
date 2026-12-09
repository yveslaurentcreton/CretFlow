using System.Text.Json;

namespace CretFlow.Api.Connections;

// The API names enum values in camel case: "web", "keysMissing", "reauthorizationRequired".
internal static class ConnectionApiValues
{
    public static string Of<TEnum>(TEnum value)
        where TEnum : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    public static string? Of<TEnum>(TEnum? value)
        where TEnum : struct, Enum => value is { } known ? Of(known) : null;

    public static TEnum? Parse<TEnum>(string? value)
        where TEnum : struct, Enum
    {
        foreach (var candidate in Enum.GetValues<TEnum>())
        {
            if (Of(candidate) == value)
            {
                return candidate;
            }
        }

        return null;
    }

    public static bool IsValid<TEnum>(string? value)
        where TEnum : struct, Enum => Parse<TEnum>(value) is not null;

    public static string Allowed<TEnum>()
        where TEnum : struct, Enum => string.Join(" or ", Enum.GetValues<TEnum>().Select(Of));
}

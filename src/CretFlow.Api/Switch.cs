using System.ComponentModel.DataAnnotations;

namespace CretFlow.Api;

// A CRETFLOW_ switch is true or false. It is bound as text and checked by validation: binding a value that is not
// a boolean straight to a bool throws before validation runs, and the start would not stop with a clear message.
internal static class Switch
{
    public static bool IsValid(string? value) => string.IsNullOrWhiteSpace(value) || bool.TryParse(value, out _);

    public static bool Read(string? value, bool unset) => string.IsNullOrWhiteSpace(value) ? unset : bool.Parse(value);

    public static ValidationResult Invalid(string variable, string? value, string memberName) =>
        new($"{variable} must be true or false; '{value}' is not.", [memberName]);
}

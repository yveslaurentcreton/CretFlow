using System.Collections.Frozen;
using System.Globalization;
using System.Resources;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Connectors.Google;

// Explains Google's OAuth errors to the owner. The code shown is the OAuth error value, as Google sends it. The texts
// are in GoogleErrorCatalogue.resx, under "{entry}.Explanation" and "{entry}.Action". Nothing here decides whether a
// failure is transient.
public static class GoogleErrorCatalogue
{
    private static readonly ResourceManager Texts = new(typeof(GoogleErrorCatalogue).FullName!, typeof(GoogleErrorCatalogue).Assembly);

    // redirect_uri_mismatch and client_user_mismatch are shown on Google's own page and normally never reach
    // CretFlow; they are here for completeness.
    public static IReadOnlyList<GoogleErrorEntry> Entries { get; } =
    [
        new("ConsentDeclined", ["access_denied"], GoogleGuideSections.CalendarAccess),
        new("AdminPolicyEnforced", ["admin_policy_enforced"], GoogleGuideSections.Troubleshooting),
        new("UserTypeInternal", ["org_internal"], GoogleGuideSections.ConsentScreen),
        new("ClientRejected", ["invalid_client", "deleted_client"], GoogleGuideSections.Client),
        new("GrantExpiredOrRevoked", ["invalid_grant"], GoogleGuideSections.ConsentScreen),
        new("RedirectUriMismatch", ["redirect_uri_mismatch"], GoogleGuideSections.RedirectUri),
        new("ClientUserMismatch", ["client_user_mismatch"], GoogleGuideSections.ConsentScreen),
        new("DisallowedUserAgent", ["disallowed_useragent"], GoogleGuideSections.Troubleshooting),
    ];

    private static readonly FrozenDictionary<string, GoogleErrorEntry> ByCode =
        Entries.SelectMany(entry => entry.Codes.Select(code => KeyValuePair.Create(code, entry))).ToFrozenDictionary(StringComparer.Ordinal);

    // A code the catalogue does not know is shown as it is, with the guide's troubleshooting section and nothing that
    // pretends to explain it.
    public static ProviderErrorExplanation Explain(ProviderError providerError)
    {
        var code = providerError.Error ?? "";
        return ByCode.TryGetValue(code, out var entry)
            ? new ProviderErrorExplanation(code, code, entry.Explanation, entry.Action, entry.GuideSection)
            : new ProviderErrorExplanation(code, code, Explanation: null, Action: null, GoogleGuideSections.Troubleshooting);
    }

    internal static string? Text(string name) => Texts.GetString(name, CultureInfo.CurrentUICulture);
}

// One explanation for one or more OAuth error values. GuideSection is one of GoogleGuideSections.
public sealed record GoogleErrorEntry(string Name, IReadOnlyList<string> Codes, string GuideSection)
{
    public string? Explanation => GoogleErrorCatalogue.Text($"{Name}.Explanation");

    public string? Action => GoogleErrorCatalogue.Text($"{Name}.Action");
}

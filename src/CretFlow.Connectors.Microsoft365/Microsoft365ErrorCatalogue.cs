using System.Collections.Frozen;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Connectors.Microsoft365;

// Explains Microsoft's sign-in errors to the owner. The code shown is the AADSTS number from error_codes (token
// endpoint) or from the description (redirect), else the OAuth error value. The texts are in
// Microsoft365ErrorCatalogue.resx, under "{entry}.Explanation" and "{entry}.Action". Nothing here decides whether a
// failure is transient: Microsoft says the AADSTS numbers may change, so only the OAuth error value does that.
public static partial class Microsoft365ErrorCatalogue
{
    private const string CodePrefix = "AADSTS";

    private static readonly ResourceManager Texts = new(typeof(Microsoft365ErrorCatalogue).FullName!, typeof(Microsoft365ErrorCatalogue).Assembly);

    public static IReadOnlyList<Microsoft365ErrorEntry> Entries { get; } =
    [
        new("AppNotFound", ["AADSTS700016"], Microsoft365GuideSections.Registration),
        new("RedirectUriMismatch", ["AADSTS50011"], Microsoft365GuideSections.RedirectUri),
        new("SecretSentByPublicClient", ["AADSTS700025"], Microsoft365GuideSections.Shapes),
        new("SecretRequired", ["AADSTS7000218"], Microsoft365GuideSections.Shapes),
        new("SecretInvalid", ["AADSTS7000215", "AADSTS7000222"], Microsoft365GuideSections.Secret),
        new("AdminApprovalRequired", ["AADSTS65001", "AADSTS90094", "AADSTS90095"], Microsoft365GuideSections.WhatToAskTheClientsIt),
        new("ConsentDeclined", ["AADSTS65004", "access_denied"], Microsoft365GuideSections.Permissions),
        new("ConditionalAccessBlocked", ["AADSTS53003", "AADSTS53000", "AADSTS53001"], Microsoft365GuideSections.WhatToAskTheClientsIt),
        new("AccountNotInTenant", ["AADSTS50020"], Microsoft365GuideSections.Registration),
        new("AssignmentRequired", ["AADSTS50105"], Microsoft365GuideSections.WhatToAskTheClientsIt),
        new("CodeExpiredOrUsed", ["AADSTS54005", "invalid_grant"], GuideSection: null),
        new("GrantExpired", ["AADSTS700082", "AADSTS50173", "AADSTS70043"], Microsoft365GuideSections.Reauthorization),
        new("MultifactorRequired", ["AADSTS50076", "AADSTS50079"], Microsoft365GuideSections.Reauthorization),
    ];

    private static readonly FrozenDictionary<string, Microsoft365ErrorEntry> ByCode =
        Entries.SelectMany(entry => entry.Codes.Select(code => KeyValuePair.Create(code, entry))).ToFrozenDictionary(StringComparer.Ordinal);

    // A code the catalogue does not know is shown as it is, with the guide's troubleshooting section and nothing that
    // pretends to explain it. An AADSTS code that is unknown is not explained by its OAuth error value either.
    public static ProviderErrorExplanation Explain(ProviderError providerError)
    {
        var error = providerError.Error ?? "";
        var code = Code(providerError);
        return ByCode.TryGetValue(code, out var entry)
            ? new ProviderErrorExplanation(code, error, entry.Explanation, entry.Action, entry.GuideSection)
            : new ProviderErrorExplanation(code, error, Explanation: null, Action: null, Microsoft365GuideSections.Troubleshooting);
    }

    public static string Code(ProviderError providerError)
    {
        var number = providerError.ErrorCodes?.FirstOrDefault(code => code > 0) ?? 0;
        if (number > 0)
        {
            return $"{CodePrefix}{number}";
        }

        if (providerError.Description is { } description && CodeInDescription().Match(description) is { Success: true } match)
        {
            return match.Value;
        }

        return providerError.Error ?? "";
    }

    internal static string? Text(string name) => Texts.GetString(name, CultureInfo.CurrentUICulture);

    [GeneratedRegex(@"\bAADSTS[0-9]{1,12}\b", RegexOptions.CultureInvariant)]
    private static partial Regex CodeInDescription();
}

// One explanation for one or more codes. GuideSection is one of Microsoft365GuideSections, or null when no section of
// the guide helps.
public sealed record Microsoft365ErrorEntry(string Name, IReadOnlyList<string> Codes, string? GuideSection)
{
    public string? Explanation => Microsoft365ErrorCatalogue.Text($"{Name}.Explanation");

    public string? Action => Microsoft365ErrorCatalogue.Text($"{Name}.Action");
}

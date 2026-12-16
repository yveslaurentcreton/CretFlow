using System.Collections.Frozen;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Connectors.Microsoft365;

// Explains Microsoft's sign-in errors to the owner. The code shown is the AADSTS number from error_codes (token
// endpoint) or from the description (redirect), else the OAuth error value. An OAuth error value without a number can
// mean different things at different stages: invalid_grant is a sign-in code that expired or was used at a redemption,
// and an authorization that expired or was revoked at a refresh. The texts are in Microsoft365ErrorCatalogue.resx,
// under "{entry}.Explanation" and "{entry}.Action". Nothing here decides whether a failure is transient: Microsoft says
// the AADSTS numbers may change, so only the OAuth error value does that.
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
        new("AdminApprovalRequired", ["AADSTS65001", "AADSTS90094", "AADSTS90095"], Microsoft365GuideSections.WhatToAskTheTenantsAdministrator),
        new("ConsentDeclined", ["AADSTS65004", "access_denied"], Microsoft365GuideSections.Permissions),
        new("ConditionalAccessBlocked", ["AADSTS53003", "AADSTS53000", "AADSTS53001"], Microsoft365GuideSections.WhatToAskTheTenantsAdministrator),
        new("AccountNotInTenant", ["AADSTS50020"], Microsoft365GuideSections.Registration),
        new("AssignmentRequired", ["AADSTS50105"], Microsoft365GuideSections.WhatToAskTheTenantsAdministrator),
        new("CodeExpiredOrUsed", ["AADSTS54005"], GuideSection: null) { StageErrors = [new(ProviderErrorStage.Redemption, "invalid_grant")] },
        new("GrantExpired", ["AADSTS700082", "AADSTS50173", "AADSTS70043"], Microsoft365GuideSections.Reauthorization) { StageErrors = [new(ProviderErrorStage.Refresh, "invalid_grant")] },
        new("MultifactorRequired", ["AADSTS50076", "AADSTS50079"], Microsoft365GuideSections.Reauthorization),
    ];

    private static readonly FrozenDictionary<string, Microsoft365ErrorEntry> ByCode =
        Entries.SelectMany(entry => entry.Codes.Select(code => KeyValuePair.Create(code, entry))).ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<Microsoft365StageError, Microsoft365ErrorEntry> ByStageError =
        Entries.SelectMany(entry => entry.StageErrors.Select(code => KeyValuePair.Create(code, entry))).ToFrozenDictionary();

    // A code the catalogue does not know is shown as it is, with the guide's troubleshooting section and nothing that
    // pretends to explain it. An AADSTS code that is unknown is not explained by its OAuth error value either, and an
    // OAuth error value that the catalogue explains only at another stage is not explained at this one.
    public static ProviderErrorExplanation Explain(ProviderError providerError, ProviderErrorStage stage)
    {
        var error = providerError.Error ?? "";
        var code = Code(providerError);
        return ByStageError.TryGetValue(new Microsoft365StageError(stage, code), out var entry) || ByCode.TryGetValue(code, out entry)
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
// the guide helps. StageErrors are OAuth error values the entry explains only at the stage named with them.
public sealed record Microsoft365ErrorEntry(string Name, IReadOnlyList<string> Codes, string? GuideSection)
{
    public IReadOnlyList<Microsoft365StageError> StageErrors { get; init; } = [];

    public string? Explanation => Microsoft365ErrorCatalogue.Text($"{Name}.Explanation");

    public string? Action => Microsoft365ErrorCatalogue.Text($"{Name}.Action");
}

// A error value that an entry explains only at one stage.
public readonly record struct Microsoft365StageError(ProviderErrorStage Stage, string Error);

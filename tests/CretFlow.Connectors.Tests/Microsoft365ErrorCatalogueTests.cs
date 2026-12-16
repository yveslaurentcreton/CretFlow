using System.Globalization;
using System.Resources;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Microsoft365;

namespace CretFlow.Connectors.Tests;

// The Microsoft 365 error catalogue (REQ-013): every code of S-012's table has an explanation and an action in the
// .resx and a guide section that the setup guide must provide; any other code is shown as it is.
public sealed class Microsoft365ErrorCatalogueTests
{
    // S-012's table: each code with the guide section it points to; null for "none".
    public static TheoryData<string, string?> CataloguedCodes() => new()
    {
        { "AADSTS700016", Microsoft365GuideSections.Registration },
        { "AADSTS50011", Microsoft365GuideSections.RedirectUri },
        { "AADSTS700025", Microsoft365GuideSections.Shapes },
        { "AADSTS7000218", Microsoft365GuideSections.Shapes },
        { "AADSTS7000215", Microsoft365GuideSections.Secret },
        { "AADSTS7000222", Microsoft365GuideSections.Secret },
        { "AADSTS65001", Microsoft365GuideSections.WhatToAskTheTenantsAdministrator },
        { "AADSTS90094", Microsoft365GuideSections.WhatToAskTheTenantsAdministrator },
        { "AADSTS90095", Microsoft365GuideSections.WhatToAskTheTenantsAdministrator },
        { "AADSTS65004", Microsoft365GuideSections.Permissions },
        { "access_denied", Microsoft365GuideSections.Permissions },
        { "AADSTS53003", Microsoft365GuideSections.WhatToAskTheTenantsAdministrator },
        { "AADSTS53000", Microsoft365GuideSections.WhatToAskTheTenantsAdministrator },
        { "AADSTS53001", Microsoft365GuideSections.WhatToAskTheTenantsAdministrator },
        { "AADSTS50020", Microsoft365GuideSections.Registration },
        { "AADSTS50105", Microsoft365GuideSections.WhatToAskTheTenantsAdministrator },
        { "AADSTS54005", null },
        { "AADSTS700082", Microsoft365GuideSections.Reauthorization },
        { "AADSTS50173", Microsoft365GuideSections.Reauthorization },
        { "AADSTS70043", Microsoft365GuideSections.Reauthorization },
        { "AADSTS50076", Microsoft365GuideSections.Reauthorization },
        { "AADSTS50079", Microsoft365GuideSections.Reauthorization },
    };

    // The codes the catalogue explains at one stage only (S-015): invalid_grant without an AADSTS number.
    public static TheoryData<ProviderErrorStage, string, string, string?> StageErrors() => new()
    {
        { ProviderErrorStage.Redemption, "invalid_grant", "CodeExpiredOrUsed", null },
        { ProviderErrorStage.Refresh, "invalid_grant", "GrantExpired", Microsoft365GuideSections.Reauthorization },
    };

    [Theory]
    [MemberData(nameof(CataloguedCodes))]
    public void Explain_CodeOfTheTable_HasAnExplanationAnActionAndItsGuideSectionAtEveryStage(string code, string? guideSection)
    {
        // Arrange
        var providerError = code.StartsWith("AADSTS", StringComparison.Ordinal)
            ? new ProviderError("invalid_request", $"{code}: synthetic description.", [])
            : new ProviderError(code, "synthetic description.", []);

        // Act
        var explanations = Enum.GetValues<ProviderErrorStage>().Select(stage => Microsoft365ErrorCatalogue.Explain(providerError, stage)).ToList();

        // Assert
        Assert.All(explanations, explanation =>
        {
            Assert.Equal(code, explanation.Code);
            Assert.False(string.IsNullOrWhiteSpace(explanation.Explanation));
            Assert.False(string.IsNullOrWhiteSpace(explanation.Action));
            Assert.Equal(guideSection, explanation.GuideSection);
        });
        Assert.Single(explanations.Distinct());
    }

    [Theory]
    [MemberData(nameof(StageErrors))]
    public void Explain_InvalidGrantWithoutANumber_IsExplainedByTheEntryOfItsStage(ProviderErrorStage stage, string error, string entryName, string? guideSection)
    {
        // Arrange
        var entry = Microsoft365ErrorCatalogue.Entries.Single(candidate => candidate.Name == entryName);

        // Act
        var explanation = Microsoft365ErrorCatalogue.Explain(new ProviderError(error, "synthetic description without a code.", []), stage);

        // Assert
        Assert.Equal(error, explanation.Code);
        Assert.Equal(entry.Explanation, explanation.Explanation);
        Assert.Equal(entry.Action, explanation.Action);
        Assert.Equal(guideSection, explanation.GuideSection);
    }

    [Fact]
    public void Explain_InvalidGrantWithoutANumber_ReadsAsAnExpiredCodeOnlyAtARedemptionAndAsAnExpiredGrantOnlyAtARefresh()
    {
        // Arrange
        var providerError = new ProviderError("invalid_grant", Description: null, []);

        // Act
        var redemption = Microsoft365ErrorCatalogue.Explain(providerError, ProviderErrorStage.Redemption);
        var refresh = Microsoft365ErrorCatalogue.Explain(providerError, ProviderErrorStage.Refresh);
        var redirect = Microsoft365ErrorCatalogue.Explain(providerError, ProviderErrorStage.Redirect);

        // Assert
        Assert.Contains("sign-in code expired", redemption.Explanation, StringComparison.Ordinal);
        Assert.Contains("authorization expired or was revoked", refresh.Explanation, StringComparison.Ordinal);
        Assert.Equal(Microsoft365GuideSections.Reauthorization, refresh.GuideSection);
        Assert.Null(redirect.Explanation);
        Assert.Null(redirect.Action);
        Assert.Equal(Microsoft365GuideSections.Troubleshooting, redirect.GuideSection);
    }

    [Fact]
    public void Explain_InvalidGrantWithAnAadstsNumber_IsExplainedByTheNumberAtEveryStage()
    {
        // Act
        var explanations = Enum.GetValues<ProviderErrorStage>()
            .Select(stage => Microsoft365ErrorCatalogue.Explain(new ProviderError("invalid_grant", null, [54005]), stage))
            .Distinct()
            .ToList();

        // Assert
        var explanation = Assert.Single(explanations);
        Assert.Equal("AADSTS54005", explanation.Code);
        Assert.Contains("sign-in code expired", explanation.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void Entries_EveryGuideSection_IsOneTheSetupGuideMustProvide()
    {
        // Act
        var sections = Microsoft365ErrorCatalogue.Entries.Select(entry => entry.GuideSection).OfType<string>().Distinct().ToList();

        // Assert
        Assert.All(sections, section => Assert.Contains(section, Microsoft365GuideSections.All));
        Assert.Contains(Microsoft365GuideSections.Troubleshooting, Microsoft365GuideSections.All);
    }

    [Fact]
    public void Entries_EveryCode_IsInTheTableOnceAndEveryTextOfTheResxBelongsToAnEntry()
    {
        // Arrange
        var tableCodes = CataloguedCodes().Select(row => row.Data.Item1).Order(StringComparer.Ordinal).ToList();
        var resources = new ResourceManager(typeof(Microsoft365ErrorCatalogue).FullName!, typeof(Microsoft365ErrorCatalogue).Assembly)
            .GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: true)!;
        var expectedKeys = Microsoft365ErrorCatalogue.Entries.SelectMany(entry => new[] { $"{entry.Name}.Explanation", $"{entry.Name}.Action" });

        // Act
        var catalogueCodes = Microsoft365ErrorCatalogue.Entries.SelectMany(entry => entry.Codes).Order(StringComparer.Ordinal).ToList();
        var catalogueStageErrors = Microsoft365ErrorCatalogue.Entries.SelectMany(entry => entry.StageErrors.Select(code => (code.Stage, code.Error, entry.Name))).Order().ToList();
        var resourceKeys = resources.Cast<System.Collections.DictionaryEntry>().Select(entry => (string)entry.Key);

        // Assert
        Assert.Equal(tableCodes, catalogueCodes);
        Assert.Equal(StageErrors().Select(row => (row.Data.Item1, row.Data.Item2, row.Data.Item3)).Order(), catalogueStageErrors);
        Assert.Equal(expectedKeys.Order(StringComparer.Ordinal), resourceKeys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Explain_TokenEndpointErrorWithErrorCodes_ShowsTheAadstsCodeBesideTheOAuthError()
    {
        // Act
        var explanation = Microsoft365ErrorCatalogue.Explain(new ProviderError("invalid_client", "synthetic description without a code.", [7000215]), ProviderErrorStage.Refresh);

        // Assert
        Assert.Equal("AADSTS7000215", explanation.Code);
        Assert.Equal("invalid_client", explanation.Error);
        Assert.Equal(Microsoft365GuideSections.Secret, explanation.GuideSection);
    }

    [Fact]
    public void Explain_RedirectWithAdminConsentRequired_ExplainsThatAnAdministratorMustApprove()
    {
        // Act
        var explanation = Microsoft365ErrorCatalogue.Explain(new ProviderError("invalid_request", "AADSTS90094: The grant requires admin permission.", []), ProviderErrorStage.Redirect);

        // Assert
        Assert.Equal("AADSTS90094", explanation.Code);
        Assert.Equal("invalid_request", explanation.Error);
        Assert.Contains("administrator", explanation.Explanation, StringComparison.Ordinal);
        Assert.Equal(Microsoft365GuideSections.WhatToAskTheTenantsAdministrator, explanation.GuideSection);
    }

    // S-058: the three entries that ask for an administrator of the tenant point at the section of that name, by the
    // anchor the guide's heading has, and no other section about what to ask is left.
    [Theory]
    [InlineData("AdminApprovalRequired")]
    [InlineData("ConditionalAccessBlocked")]
    [InlineData("AssignmentRequired")]
    public void Entries_ThatNeedAnAdministratorOfTheTenant_PointAtTheSectionForTheTenantsAdministrator(string entryName)
    {
        // Act
        var entry = Microsoft365ErrorCatalogue.Entries.Single(candidate => candidate.Name == entryName);

        // Assert
        Assert.Equal("what-to-ask-the-tenants-administrator", entry.GuideSection);
        Assert.Equal("what-to-ask-the-tenants-administrator", Microsoft365GuideSections.WhatToAskTheTenantsAdministrator);
        Assert.Equal(["what-to-ask-the-tenants-administrator"], Microsoft365GuideSections.All.Where(section => section.StartsWith("what-to-ask", StringComparison.Ordinal)));
        Assert.StartsWith("Ask an administrator of the tenant ", entry.Action, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("invalid_request", "AADSTS99999: synthetic unknown error.")]
    [InlineData("access_denied", "AADSTS99999: synthetic unknown error.")]
    [InlineData("synthetic_unknown_error", null)]
    public void Explain_UnknownCode_IsShownVerbatimWithTheTroubleshootingSectionAndNoExplanation(string error, string? description)
    {
        // Act
        var explanation = Microsoft365ErrorCatalogue.Explain(new ProviderError(error, description, []), ProviderErrorStage.Redirect);

        // Assert
        Assert.Equal(description is null ? error : "AADSTS99999", explanation.Code);
        Assert.Equal(error, explanation.Error);
        Assert.Null(explanation.Explanation);
        Assert.Null(explanation.Action);
        Assert.Equal(Microsoft365GuideSections.Troubleshooting, explanation.GuideSection);
    }

    public static TheoryData<ProviderError> UnexpectedErrors() =>
    [
        new ProviderError("", null, []),
        new ProviderError("invalid_grant", "", [0, -5]),
        new ProviderError("invalid_grant", "AADSTS", []),
        new ProviderError("invalid_grant", "AADSTS1234567890123456789: synthetic overlong number.", []),
        new ProviderError("invalid_grant", new string('x', 100_000) + " AADSTS50076", [long.MaxValue]),
        new ProviderError(new string('e', 10_000), "\u0000￿", []),
        new ProviderError(null!, null, null!),
    ];

    [Theory]
    [MemberData(nameof(UnexpectedErrors))]
    public void Explain_UnexpectedErrorBody_ExplainsWithoutThrowing(ProviderError providerError)
    {
        // Act
        var exception = Record.Exception(() => Enum.GetValues<ProviderErrorStage>().Select(stage => Microsoft365ErrorCatalogue.Explain(providerError, stage)).ToList());

        // Assert
        Assert.Null(exception);
    }

    [Fact]
    public void Explain_SameAadstsNumberWithAnotherOAuthError_GivesTheSameExplanationAndNoClassification()
    {
        // Act
        var transient = Microsoft365ErrorCatalogue.Explain(new ProviderError("temporarily_unavailable", null, [700082]), ProviderErrorStage.Refresh);
        var permanent = Microsoft365ErrorCatalogue.Explain(new ProviderError("invalid_grant", null, [700082]), ProviderErrorStage.Refresh);

        // Assert
        Assert.Equal(transient with { Error = permanent.Error }, permanent);
    }
}

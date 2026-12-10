using System.Collections;
using System.Globalization;
using System.Resources;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Google;

namespace CretFlow.Connectors.Tests;

// The Google error catalogue (REQ-013): every error of S-013's list has an explanation and an action in the .resx and
// a guide section that the setup guide must provide; any other error is shown as it is.
public sealed class GoogleErrorCatalogueTests
{
    public static TheoryData<string, string> CataloguedErrors() => new()
    {
        { "access_denied", GoogleGuideSections.CalendarAccess },
        { "admin_policy_enforced", GoogleGuideSections.Troubleshooting },
        { "org_internal", GoogleGuideSections.ConsentScreen },
        { "invalid_client", GoogleGuideSections.Client },
        { "deleted_client", GoogleGuideSections.Client },
        { "redirect_uri_mismatch", GoogleGuideSections.RedirectUri },
        { "client_user_mismatch", GoogleGuideSections.ConsentScreen },
        { "disallowed_useragent", GoogleGuideSections.Troubleshooting },
    };

    // The errors the catalogue explains at one stage only (S-015).
    public static TheoryData<ProviderErrorStage, string, string, string> StageErrors() => new()
    {
        { ProviderErrorStage.Redemption, "invalid_grant", "CodeExpiredOrUsed", GoogleGuideSections.Troubleshooting },
        { ProviderErrorStage.Refresh, "invalid_grant", "GrantExpiredOrRevoked", GoogleGuideSections.ConsentScreen },
    };

    [Theory]
    [MemberData(nameof(CataloguedErrors))]
    public void Explain_ErrorOfTheList_HasAnExplanationAnActionAndItsGuideSectionAtEveryStage(string error, string guideSection)
    {
        // Act
        var explanations = Enum.GetValues<ProviderErrorStage>()
            .Select(stage => new GoogleAuthorizationProfile().ExplainError(new ProviderError(error, "synthetic description.", []), stage))
            .ToList();

        // Assert
        Assert.All(explanations, explanation =>
        {
            Assert.Equal(error, explanation.Code);
            Assert.Equal(error, explanation.Error);
            Assert.False(string.IsNullOrWhiteSpace(explanation.Explanation));
            Assert.False(string.IsNullOrWhiteSpace(explanation.Action));
            Assert.Equal(guideSection, explanation.GuideSection);
        });
        Assert.Single(explanations.Distinct());
    }

    [Theory]
    [MemberData(nameof(StageErrors))]
    public void Explain_ErrorOfOneStage_IsExplainedByTheEntryOfItsStage(ProviderErrorStage stage, string error, string entryName, string guideSection)
    {
        // Arrange
        var entry = GoogleErrorCatalogue.Entries.Single(candidate => candidate.Name == entryName);

        // Act
        var explanation = GoogleErrorCatalogue.Explain(new ProviderError(error, "synthetic description.", []), stage);

        // Assert
        Assert.Equal(error, explanation.Code);
        Assert.Equal(entry.Explanation, explanation.Explanation);
        Assert.Equal(entry.Action, explanation.Action);
        Assert.Equal(guideSection, explanation.GuideSection);
    }

    [Fact]
    public void Explain_InvalidGrant_CarriesTheTestingHintOnlyAtARefresh()
    {
        // Arrange
        var providerError = new ProviderError("invalid_grant", Description: null, []);

        // Act
        var refresh = GoogleErrorCatalogue.Explain(providerError, ProviderErrorStage.Refresh);
        var redemption = GoogleErrorCatalogue.Explain(providerError, ProviderErrorStage.Redemption);
        var redirect = GoogleErrorCatalogue.Explain(providerError, ProviderErrorStage.Redirect);

        // Assert
        Assert.Contains("Testing", refresh.Explanation, StringComparison.Ordinal);
        Assert.Contains("seven days", refresh.Explanation, StringComparison.Ordinal);
        Assert.Contains("sign-in code", redemption.Explanation, StringComparison.Ordinal);
        Assert.DoesNotContain("Testing", redemption.Explanation, StringComparison.Ordinal);
        Assert.DoesNotContain("Testing", redemption.Action, StringComparison.Ordinal);
        Assert.Null(redirect.Explanation);
        Assert.Equal(GoogleGuideSections.Troubleshooting, redirect.GuideSection);
    }

    [Fact]
    public void Entries_EveryErrorAndTextOfTheResx_BelongToTheListAndEverySectionToTheGuide()
    {
        // Arrange
        var resources = new ResourceManager(typeof(GoogleErrorCatalogue).FullName!, typeof(GoogleErrorCatalogue).Assembly)
            .GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: true)!;
        var expectedKeys = GoogleErrorCatalogue.Entries.SelectMany(entry => new[] { $"{entry.Name}.Explanation", $"{entry.Name}.Action" });

        // Act
        var codes = GoogleErrorCatalogue.Entries.SelectMany(entry => entry.Codes).Order(StringComparer.Ordinal).ToList();
        var stageCodes = GoogleErrorCatalogue.Entries.SelectMany(entry => entry.StageErrors.Select(code => (code.Stage, code.Error, entry.Name))).Order().ToList();
        var keys = resources.Cast<DictionaryEntry>().Select(entry => (string)entry.Key).Order(StringComparer.Ordinal).ToList();

        // Assert
        Assert.Equal(CataloguedErrors().Select(row => row.Data.Item1).Order(StringComparer.Ordinal), codes);
        Assert.Equal(StageErrors().Select(row => (row.Data.Item1, row.Data.Item2, row.Data.Item3)).Order(), stageCodes);
        Assert.Equal(expectedKeys.Order(StringComparer.Ordinal), keys);
        Assert.All(GoogleErrorCatalogue.Entries, entry => Assert.Contains(entry.GuideSection, GoogleGuideSections.All));
    }

    [Theory]
    [InlineData("synthetic_unknown_error")]
    [InlineData("")]
    [InlineData(null)]
    public void Explain_UnknownOrEmptyError_IsShownAsItIsWithoutAnExplanation(string? error)
    {
        // Act
        var explanation = GoogleErrorCatalogue.Explain(new ProviderError(error!, new string('x', 100_000), null!), ProviderErrorStage.Refresh);

        // Assert
        Assert.Equal(error ?? "", explanation.Code);
        Assert.Null(explanation.Explanation);
        Assert.Null(explanation.Action);
        Assert.Equal(GoogleGuideSections.Troubleshooting, explanation.GuideSection);
    }
}

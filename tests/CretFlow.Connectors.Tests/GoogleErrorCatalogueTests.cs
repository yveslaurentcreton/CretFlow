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
        { "invalid_grant", GoogleGuideSections.ConsentScreen },
        { "redirect_uri_mismatch", GoogleGuideSections.RedirectUri },
        { "client_user_mismatch", GoogleGuideSections.ConsentScreen },
        { "disallowed_useragent", GoogleGuideSections.Troubleshooting },
    };

    [Theory]
    [MemberData(nameof(CataloguedErrors))]
    public void Explain_ErrorOfTheList_HasAnExplanationAnActionAndItsGuideSection(string error, string guideSection)
    {
        // Act
        var explanation = new GoogleAuthorizationProfile().ExplainError(new ProviderError(error, "synthetic description.", []));

        // Assert
        Assert.Equal(error, explanation.Code);
        Assert.Equal(error, explanation.Error);
        Assert.False(string.IsNullOrWhiteSpace(explanation.Explanation));
        Assert.False(string.IsNullOrWhiteSpace(explanation.Action));
        Assert.Equal(guideSection, explanation.GuideSection);
    }

    [Fact]
    public void Explain_InvalidGrant_CarriesTheTestingHint()
    {
        // Act
        var explanation = GoogleErrorCatalogue.Explain(new ProviderError("invalid_grant", Description: null, []));

        // Assert
        Assert.Contains("Testing", explanation.Explanation, StringComparison.Ordinal);
        Assert.Contains("seven days", explanation.Explanation, StringComparison.Ordinal);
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
        var keys = resources.Cast<DictionaryEntry>().Select(entry => (string)entry.Key).Order(StringComparer.Ordinal).ToList();

        // Assert
        Assert.Equal(CataloguedErrors().Select(row => row.Data.Item1).Order(StringComparer.Ordinal), codes);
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
        var explanation = GoogleErrorCatalogue.Explain(new ProviderError(error!, new string('x', 100_000), null!));

        // Assert
        Assert.Equal(error ?? "", explanation.Code);
        Assert.Null(explanation.Explanation);
        Assert.Null(explanation.Action);
        Assert.Equal(GoogleGuideSections.Troubleshooting, explanation.GuideSection);
    }
}

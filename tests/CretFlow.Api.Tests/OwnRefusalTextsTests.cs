using CretFlow.Api.Connections;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Google;
using CretFlow.Connectors.Microsoft365;

namespace CretFlow.Api.Tests;

// CretFlow's own refusals of a sign-in speak the language of the connection's provider (S-053): what the wizard shows
// for a Google connection names no app registration, tenant or Microsoft, and what it shows for a Microsoft 365
// connection names nothing of Google.
public sealed class OwnRefusalTextsTests
{
    private static readonly string[] MicrosoftTerms = ["app registration", "tenant", "Entra", "Microsoft"];
    private static readonly string[] GoogleTerms = ["Google", "OAuth client"];

    public static TheoryData<string> OwnReasons() =>
        [.. Enum.GetNames<AuthorizationFailureReason>().Where(name => name != nameof(AuthorizationFailureReason.ProviderError))];

    [Theory]
    [MemberData(nameof(OwnReasons))]
    public void OwnExplanation_GoogleConnection_NamesNoTermOfMicrosoft(string reasonName)
    {
        // Act
        var (explanation, action) = GetAuthorization.OwnExplanation(Enum.Parse<AuthorizationFailureReason>(reasonName), "…", new GoogleAuthorizationProfile());

        // Assert
        Assert.NotNull(action);
        Assert.All(MicrosoftTerms, term => Assert.DoesNotContain(term, $"{explanation} {action}", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [MemberData(nameof(OwnReasons))]
    public void OwnExplanation_Microsoft365Connection_NamesNoTermOfGoogle(string reasonName)
    {
        // Act
        var (explanation, action) = GetAuthorization.OwnExplanation(Enum.Parse<AuthorizationFailureReason>(reasonName), "…", new Microsoft365AuthorizationProfile());

        // Assert
        Assert.NotNull(action);
        Assert.All(GoogleTerms, term => Assert.DoesNotContain(term, $"{explanation} {action}", StringComparison.OrdinalIgnoreCase));
    }
}

using CretFlow.Connectors.Authorization;

namespace CretFlow.Connectors.Tests;

// The contract types carry tokens between the OAuth client and the rest of CretFlow; formatting one for a log line or
// an exception message must not print them.
public sealed class AuthorizationContractTests
{
    private const string AccessToken = "synthetic-access-token-1";
    private const string RefreshToken = "synthetic-refresh-token-1";
    private const string IdToken = "synthetic-id-token-1";

    [Fact]
    public void ToString_IssuedAccessToken_ShowsTheExpiryButNotTheToken()
    {
        // Arrange
        var expiresAt = new DateTimeOffset(2026, 12, 9, 11, 0, 0, TimeSpan.Zero);
        AccessTokenResult issued = new AccessTokenResult.Issued(AccessToken, expiresAt);

        // Act
        var text = $"{issued}";

        // Assert
        Assert.DoesNotContain(AccessToken, text, StringComparison.Ordinal);
        Assert.Contains("2026-12-09T11:00:00", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ToString_TokenResponseAndItsContext_ShowNoToken()
    {
        // Arrange
        var response = new TokenResponse { AccessToken = AccessToken, RefreshToken = RefreshToken, IdToken = IdToken, Scope = "openid" };
        var context = new TokenResponseContext(TokenResponseKind.Redemption, ["openid"], response);

        // Act
        var text = $"{response} {context}";

        // Assert
        Assert.DoesNotContain(AccessToken, text, StringComparison.Ordinal);
        Assert.DoesNotContain(RefreshToken, text, StringComparison.Ordinal);
        Assert.DoesNotContain(IdToken, text, StringComparison.Ordinal);
    }
}

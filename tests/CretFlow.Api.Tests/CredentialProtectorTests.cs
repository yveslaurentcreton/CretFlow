using CretFlow.Api.Connections;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests;

public sealed class CredentialProtectorTests : IDisposable
{
    private const string SyntheticRefreshToken = "synthetic-refresh-token-1";

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void Unprotect_ValueOfTheSameKind_ReturnsIt()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        var protector = application.Services.GetRequiredService<ICredentialProtector>();
        var protectedValue = protector.Protect(CredentialKind.RefreshToken, SyntheticRefreshToken);

        // Act
        var unprotection = protector.Unprotect(CredentialKind.RefreshToken, protectedValue);

        // Assert
        Assert.DoesNotContain(SyntheticRefreshToken, protectedValue.Value, StringComparison.Ordinal);
        Assert.Equal(SyntheticRefreshToken, Assert.IsType<CredentialUnprotection.Unprotected>(unprotection).Value);
    }

    [Theory]
    [InlineData(nameof(CredentialKind.ClientSecret))]
    [InlineData(nameof(CredentialKind.PkceVerifier))]
    public void Unprotect_ValueOfAnotherKind_IsUndecryptable(string otherKind)
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        var protector = application.Services.GetRequiredService<ICredentialProtector>();
        var protectedValue = protector.Protect(CredentialKind.RefreshToken, SyntheticRefreshToken);

        // Act
        var unprotection = protector.Unprotect(Enum.Parse<CredentialKind>(otherKind), protectedValue);

        // Assert
        Assert.IsType<CredentialUnprotection.Undecryptable>(unprotection);
    }

    [Theory]
    [InlineData("not protected at all")]
    [InlineData("")]
    public void Unprotect_ValueThatIsNoProtectedValue_IsUndecryptable(string stored)
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        var protector = application.Services.GetRequiredService<ICredentialProtector>();

        // Act
        var unprotection = protector.Unprotect(CredentialKind.ClientSecret, new ProtectedCredential(stored));

        // Assert
        Assert.IsType<CredentialUnprotection.Undecryptable>(unprotection);
    }

    [Fact]
    public void Unprotect_AnotherKeyRing_IsUndecryptable()
    {
        // Arrange
        ProtectedCredential protectedValue;
        using (var first = new CretFlowApplication(_directory))
        {
            protectedValue = first.Services.GetRequiredService<ICredentialProtector>().Protect(CredentialKind.RefreshToken, SyntheticRefreshToken);
        }

        using var second = new CretFlowApplication(_directory).WithSetting("CRETFLOW_KEYS_DIR", Path.Combine(_directory.Root, "other-keys"));

        // Act
        var unprotection = second.Services.GetRequiredService<ICredentialProtector>().Unprotect(CredentialKind.RefreshToken, protectedValue);

        // Assert
        Assert.IsType<CredentialUnprotection.Undecryptable>(unprotection);
    }

    [Fact]
    public void ToString_UnprotectedValueAndProtectedValue_ShowsNeither()
    {
        // Arrange
        var unprotected = new CredentialUnprotection.Unprotected(SyntheticRefreshToken);
        var protectedValue = new ProtectedCredential("protected-refresh-token-1");

        // Act
        var texts = $"{unprotected} {protectedValue}";

        // Assert
        Assert.DoesNotContain(SyntheticRefreshToken, texts, StringComparison.Ordinal);
        Assert.DoesNotContain("protected-refresh-token-1", texts, StringComparison.Ordinal);
    }
}

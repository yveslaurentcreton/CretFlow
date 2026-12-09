using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests;

public sealed class DataProtectionTests : IDisposable
{
    private const string SyntheticSecret = "synthetic-refresh-token-for-tests";

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void Unprotect_AfterRestart_ReturnsTheValueWithTheKeyRingFromTheKeysDirectory()
    {
        // Arrange
        string protectedValue;
        using (var first = new CretFlowApplication(_directory))
        {
            protectedValue = Protector(first).Protect(SyntheticSecret);
        }

        using var second = new CretFlowApplication(_directory);

        // Act
        var unprotected = Protector(second).Unprotect(protectedValue);

        // Assert
        Assert.Equal(SyntheticSecret, unprotected);
        Assert.NotEmpty(Directory.GetFiles(_directory.KeysDirectory, "key-*.xml"));
        Assert.Empty(Directory.GetFiles(_directory.DataDirectory, "key-*.xml", SearchOption.AllDirectories));
    }

    private static IDataProtector Protector(CretFlowApplication application) =>
        application.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("CretFlow.Api.Tests");
}

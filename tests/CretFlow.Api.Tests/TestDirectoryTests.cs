namespace CretFlow.Api.Tests;

public sealed class TestDirectoryTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Parent_NotConfigured_IsTheSystemTemporaryDirectory(string? configured)
    {
        // Act
        var parent = TestDirectory.Parent(configured);

        // Assert
        Assert.Equal(Path.GetTempPath(), parent);
    }

    [Fact]
    public void Parent_Configured_IsTheConfiguredDirectory()
    {
        // Arrange
        var configured = Path.Combine(Path.GetTempPath(), "cretflow-test-parent");

        // Act
        var parent = TestDirectory.Parent(configured);

        // Assert
        Assert.Equal(configured, parent);
    }
}

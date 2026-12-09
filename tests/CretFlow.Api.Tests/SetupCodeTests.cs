using CretFlow.Api.Access;

namespace CretFlow.Api.Tests;

public sealed class SetupCodeTests
{
    [Fact]
    public void Display_NewCode_IsFourGroupsOfFourWithoutLookAlikes()
    {
        // Act
        var display = new SetupCode().Display;

        // Assert
        Assert.Matches("^[2-9A-HJ-NP-Z]{4}(-[2-9A-HJ-NP-Z]{4}){3}$", display);
        Assert.Equal(32, SetupCode.Alphabet.Distinct().Count());
        Assert.Equal(80, SetupCode.Length * Math.Log2(SetupCode.Alphabet.Length));
    }

    [Fact]
    public void New_TwoCodes_Differ()
    {
        // Act
        var first = new SetupCode().Display;
        var second = new SetupCode().Display;

        // Assert
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Matches_TypedWithoutDashesInLowerCaseWithSpaces_IsTrue()
    {
        // Arrange
        var code = new SetupCode();
        var typed = $"  {code.Display.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant()[..8]} {code.Display.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant()[8..]} ";

        // Act
        var matches = code.Matches(typed);

        // Assert
        Assert.True(matches);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("K7QF-2MXP-9RTD")]
    [InlineData("K7QF-2MXP-9RTD-4HWN-K7QF")]
    [InlineData("ÄÄÄÄ-ÄÄÄÄ-ÄÄÄÄ-ÄÄÄÄ")]
    public void Matches_MissingShortLongOrForeign_IsFalse(string? candidate)
    {
        // Arrange
        var code = new SetupCode();

        // Act
        var matches = code.Matches(candidate);

        // Assert
        Assert.False(matches);
    }

    [Fact]
    public void Matches_AfterRetire_IsFalse()
    {
        // Arrange
        var code = new SetupCode();
        code.Retire();

        // Act
        var matches = code.Matches(code.Display);

        // Assert
        Assert.False(matches);
    }
}

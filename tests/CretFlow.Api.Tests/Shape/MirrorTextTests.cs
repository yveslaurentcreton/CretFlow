using CretFlow.Api.Flows.Shape;

namespace CretFlow.Api.Tests.Shape;

// The text rules: the cut at 8,000 characters (REQ-034, third scenario) and safe single- and multi-line text.
public sealed class MirrorTextTests
{
    private const string Note = "\n(shortened by CretFlow)";

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(8_000)]
    public void Cut_DescriptionOfAtMost8000Characters_IsUnchanged(int length)
    {
        // Arrange
        var description = new string('a', length);

        // Act
        var cut = MirrorText.Cut(description);

        // Assert
        Assert.Equal(description, cut);
    }

    [Theory]
    [InlineData(8_001)]
    [InlineData(20_000)]
    [InlineData(1_000_000)]
    public void Cut_LongerDescription_IsAtMost8000CharactersWithTheNoteOnItsOwnLastLine(int length)
    {
        // Arrange
        var description = new string('a', length);

        // Act
        var cut = MirrorText.Cut(description);

        // Assert
        Assert.Equal(8_000, cut.Length);
        Assert.Equal(new string('a', 8_000 - Note.Length) + Note, cut);
    }

    [Fact]
    public void Cut_SurrogatePairAcrossTheLimit_IsNotSplit()
    {
        // Arrange: the pair takes the last kept position and the first dropped one.
        var kept = 8_000 - Note.Length;
        var description = new string('a', kept - 1) + "\ud83d\ude00" + new string('b', 100);

        // Act
        var cut = MirrorText.Cut(description);

        // Assert
        Assert.Equal(new string('a', kept - 1) + Note, cut);
    }

    [Fact]
    public void Cut_CombiningCharactersAcrossTheLimit_StayWithTheirBase()
    {
        // Arrange: "e" and two combining accents start two positions before the limit.
        var kept = 8_000 - Note.Length;
        var description = new string('a', kept - 2) + "e\u0301\u0302" + new string('b', 100);

        // Act
        var cut = MirrorText.Cut(description);

        // Assert
        Assert.Equal(new string('a', kept - 2) + Note, cut);
    }

    [Fact]
    public void Cut_TextEndingInWhiteSpaceAtTheLimit_HasNoWhiteSpaceBeforeTheNote()
    {
        // Arrange
        var kept = 8_000 - Note.Length;
        var description = new string('a', kept - 3) + " \n " + new string('b', 100);

        // Act
        var cut = MirrorText.Cut(description);

        // Assert
        Assert.Equal(new string('a', kept - 3) + Note, cut);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData(" \t\r\n ", null)]
    [InlineData(" Contoso ", "Contoso")]
    [InlineData("Contoso\r\n  \u0085review", "Contoso review")]
    [InlineData("Contoso\u0000\u001b\u007fFabrikam", "Contoso Fabrikam")]
    [InlineData("\ud83d\ude00\u200d\ud83d\udcbb", "\ud83d\ude00\u200d\ud83d\udcbb")]
    public void SingleLine_GivenText_IsOneTrimmedLineOfWellFormedText(string? text, string? expected)
    {
        // Act
        var line = MirrorText.SingleLine(text);

        // Assert
        Assert.Equal(expected, line);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(" \r\n\t ", null)]
    [InlineData("Contoso\r\nFabrikam\rreview\u2028end", "Contoso\nFabrikam\nreview\nend")]
    [InlineData("a\tb\u0000c\u0007d", "a b c d")]
    [InlineData("\n\nContoso   \n\n\n\n Fabrikam\n\n", "Contoso\n\n Fabrikam")]
    public void PlainText_GivenText_HasOnlyLineFeedsAsControlsAndAtMostOneBlankLineInARow(string? text, string? expected)
    {
        // Act
        var plain = MirrorText.PlainText(text);

        // Assert
        Assert.Equal(expected, plain);
    }

    // Lone surrogates are built in code: an attribute's strings are stored as UTF-8 and cannot hold them.
    [Fact]
    public void SingleLineAndPlainText_LoneSurrogates_BecomeTheReplacementCharacter()
    {
        // Arrange
        var text = "a" + '\ud800' + "b" + '\udc00' + "c" + '\udbff';

        // Act
        var line = MirrorText.SingleLine(text);
        var plain = MirrorText.PlainText(text);
        var wellFormed = MirrorText.WellFormed(text);

        // Assert
        Assert.Equal("a\ufffdb\ufffdc\ufffd", line);
        Assert.Equal("a\ufffdb\ufffdc\ufffd", plain);
        Assert.Equal("a\ufffdb\ufffdc\ufffd", wellFormed);
    }
}

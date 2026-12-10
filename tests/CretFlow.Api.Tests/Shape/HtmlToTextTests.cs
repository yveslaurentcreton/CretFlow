using CretFlow.Api.Flows.Shape;

namespace CretFlow.Api.Tests.Shape;

// The hand-written conversion of an HTML body to plain text for detail level "full" (REQ-032, third scenario).
public sealed class HtmlToTextTests
{
    [Theory]
    [InlineData("<p>Contoso</p><p>Fabrikam</p>", "Contoso\nFabrikam")]
    [InlineData("<div>Contoso<div>Fabrikam</div>review</div>", "Contoso\nFabrikam\nreview")]
    [InlineData("<h1>Agenda</h1>Budget", "Agenda\nBudget")]
    [InlineData("<table><tr><td>Contoso</td><td>Fabrikam</td></tr><tr><td>Alex</td></tr></table>", "Contoso Fabrikam\nAlex")]
    [InlineData("<P CLASS=\"x\">Contoso</P ><DIV>Fabrikam</DIV>", "Contoso\nFabrikam")]
    public void Convert_BlockElements_BecomeLineBreaks(string html, string expected)
    {
        // Act
        var text = HtmlToText.Convert(html);

        // Assert
        Assert.Equal(expected, text);
    }

    [Theory]
    [InlineData("Contoso<br>Fabrikam", "Contoso\nFabrikam")]
    [InlineData("Contoso<br/>Fabrikam<BR />review", "Contoso\nFabrikam\nreview")]
    [InlineData("Contoso<br><br>Fabrikam", "Contoso\n\nFabrikam")]
    public void Convert_LineBreakElement_BecomesALineBreak(string html, string expected)
    {
        // Act
        var text = HtmlToText.Convert(html);

        // Assert
        Assert.Equal(expected, text);
    }

    [Fact]
    public void Convert_RunsOfBlankLines_AreCollapsedToOne()
    {
        // Act
        var text = HtmlToText.Convert("<p>Contoso</p><br><br><br><br><p>&nbsp;</p><br>Fabrikam<br><br><br>");

        // Assert
        Assert.Equal("Contoso\n\nFabrikam", text);
    }

    [Fact]
    public void Convert_ListItems_StartWithADash()
    {
        // Act
        var text = HtmlToText.Convert("Topics:<ul>\n  <li>Budget</li>\n  <li><p>Planning</p></li>\n</ul><ol><li>First</ol>");

        // Assert
        Assert.Equal("Topics:\n- Budget\n- Planning\n- First", text);
    }

    [Theory]
    [InlineData("See <a href=\"https://contoso.example/notes\">the notes</a>.", "See the notes (https://contoso.example/notes).")]
    [InlineData("See <a href='https://contoso.example/a?b=1&amp;c=2'>notes</a>", "See notes (https://contoso.example/a?b=1&c=2)")]
    [InlineData("<a href=https://contoso.example/x>notes</a>", "notes (https://contoso.example/x)")]
    [InlineData("<a href=\"https://contoso.example/x\">https://contoso.example/x</a>", "https://contoso.example/x")]
    [InlineData("<a href=\"https://contoso.example/x\"></a>", "https://contoso.example/x")]
    [InlineData("<a name=\"top\">Top</a>", "Top")]
    [InlineData("<a href=\"mailto:alex@example.com\">Alex Example</a>", "Alex Example (mailto:alex@example.com)")]
    [InlineData("<a data-href=\"x\" href=\"https://contoso.example/y\">notes</a>", "notes (https://contoso.example/y)")]
    public void Convert_Link_IsItsTextFollowedByTheAddressInBrackets(string html, string expected)
    {
        // Act
        var text = HtmlToText.Convert(html);

        // Assert
        Assert.Equal(expected, text);
    }

    [Theory]
    [InlineData("Contoso &amp; Fabrikam", "Contoso & Fabrikam")]
    [InlineData("&lt;b&gt; &quot;x&quot; &#39;y&#39; &apos;z&apos;", "<b> \"x\" 'y' 'z'")]
    [InlineData("caf&eacute; &euro;5 &copy;", "caf\u00e9 \u20ac5 \u00a9")]
    [InlineData("&#233;&#xE9;&#X1F600;", "\u00e9\u00e9\ud83d\ude00")]
    [InlineData("a&nbsp;&nbsp;b", "a  b")]
    [InlineData("&unknownentity; &amp", "&unknownentity; &amp")]
    [InlineData("&#0;&#xD800;&#x110000;&#99999999999;x", "\ufffd\ufffd\ufffd\ufffdx")]
    public void Convert_Entities_AreDecoded(string html, string expected)
    {
        // Act
        var text = HtmlToText.Convert(html);

        // Assert
        Assert.Equal(expected, text);
    }

    [Theory]
    [InlineData("Contoso<script>alert('Fabrikam')</script> review", "Contoso review")]
    [InlineData("<style type=\"text/css\">p { color: red; }</style>Contoso", "Contoso")]
    [InlineData("<SCRIPT>var a = '</div>';</SCRIPT>Contoso", "Contoso")]
    [InlineData("Contoso<script>never closed <p>Fabrikam</p>", "Contoso")]
    [InlineData("Contoso<!-- Fabrikam -->review", "Contosoreview")]
    [InlineData("<!DOCTYPE html><?xml version=\"1.0\"?>Contoso", "Contoso")]
    public void Convert_ScriptStyleAndComments_AreDropped(string html, string expected)
    {
        // Act
        var text = HtmlToText.Convert(html);

        // Assert
        Assert.Equal(expected, text);
    }

    [Theory]
    [InlineData("Contoso <b>and</b>   <i>Fabrikam</i>\n\treview", "Contoso and Fabrikam review")]
    [InlineData("  <p>  Contoso  </p>  ", "Contoso")]
    [InlineData("a < b and c > d", "a < b and c > d")]
    [InlineData("Contoso <unclosed", "Contoso <unclosed")]
    [InlineData("Contoso <b title=\"x > y\">Fabrikam</b>", "Contoso Fabrikam")]
    [InlineData("", "")]
    public void Convert_InlineTextAndMalformedMarkup_GiveReadableText(string html, string expected)
    {
        // Act
        var text = HtmlToText.Convert(html);

        // Assert
        Assert.Equal(expected, text);
    }

    [Fact]
    public void Convert_OutlookStyleBody_GivesReadableTextWithoutTags()
    {
        // Arrange
        const string html = """
            <html>
            <head>
            <meta http-equiv="Content-Type" content="text/html; charset=utf-8">
            <style type="text/css" style="display:none;"> P {margin-top:0;margin-bottom:0;} </style>
            </head>
            <body dir="ltr">
            <div class="elementToProof" style="font-family: Aptos, sans-serif; font-size: 12pt;">
            Hello Alex,</div>
            <div class="elementToProof">Agenda for the Contoso review:<br>
            </div>
            <ul>
            <li>Budget &amp; planning</li><li>Next steps</li></ul>
            <div><br></div>
            <div>Robin</div>
            </body>
            </html>
            """;

        // Act
        var text = HtmlToText.Convert(html);

        // Assert
        Assert.Equal("Hello Alex,\nAgenda for the Contoso review:\n- Budget & planning\n- Next steps\n\nRobin", text);
    }

    [Fact]
    public void Convert_LongDeeplyNestedMarkup_FinishesAndKeepsTheText()
    {
        // Arrange
        var html = string.Concat(Enumerable.Repeat("<div><span>", 50_000)) + "Contoso" + string.Concat(Enumerable.Repeat("</span></div>", 50_000)) + new string('<', 100_000);

        // Act
        var text = HtmlToText.Convert(html);

        // Assert
        Assert.StartsWith("Contoso", text, StringComparison.Ordinal);
    }

    // Each link's end looks back at the text since its start; with 100,000 open links that look must not copy the text
    // again for every one of them. Linear, this takes well under a second; quadratic, minutes.
    [Fact(Timeout = 30_000)]
    public async Task Convert_ManyNestedLinksWithText_FinishesInLinearTime()
    {
        // Arrange
        var html = string.Concat(Enumerable.Repeat("<a href=\"https://contoso.example/x\">Contoso ", 100_000)) + string.Concat(Enumerable.Repeat("</a>", 100_000));

        // Act
        var text = await Task.Run(() => HtmlToText.Convert(html), TestContext.Current.CancellationToken);

        // Assert
        Assert.StartsWith("Contoso Contoso", text, StringComparison.Ordinal);
        Assert.EndsWith("(https://contoso.example/x)", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<a href=\"https://contoso.example/x\"> https://contoso.example/x </a>", "https://contoso.example/x")]
    [InlineData("<a href=\"https://contoso.example/x\"><b>https://contoso.example/</b>x</a>", "https://contoso.example/x")]
    [InlineData("<a href=\"https://contoso.example/x\">Contoso https://contoso.example/x</a>", "Contoso https://contoso.example/x (https://contoso.example/x)")]
    [InlineData("<a href=\"https://contoso.example/x\">- https://contoso.example/x</a>", "- https://contoso.example/x (https://contoso.example/x)")]
    [InlineData("<a href=\"https://contoso.example/x\"> <br> </a>", "https://contoso.example/x")]
    [InlineData("<a href=\"x\">x<a href=\"y\">y</a></a>", "xy (x)")]
    public void Convert_LinkWhoseTextIsOrHoldsTheAddress_AddsTheAddressOnlyWhenTheTextIsNotTheAddress(string html, string expected)
    {
        // Act
        var text = HtmlToText.Convert(html);

        // Assert
        Assert.Equal(expected, text);
    }

    // A quoted attribute value that never closes swallows every ">" after it, so the rest holds whole tags; a browser
    // shows nothing of it, and the text must not carry those tags either.
    [Theory]
    [InlineData("Contoso<p class='x>Fabrikam</p><a href=\"https://contoso.example/x\">join</a>")]
    [InlineData("Contoso<img alt=\"x><script>alert(1)</script>")]
    public void Convert_TagWithAnUnclosedQuote_DropsTheRestWithItsMarkup(string html)
    {
        // Act
        var text = HtmlToText.Convert(html);

        // Assert
        Assert.Equal("Contoso", text);
    }
}

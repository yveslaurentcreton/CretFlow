using System.Net;
using System.Text;

namespace CretFlow.Api.Flows.Shape;

// Turns an HTML body into readable plain text for detail level "full" (REQ-032), written by hand: block elements and
// table rows become line breaks, <br> a line break, a list item a line that starts with "- ", a link its text followed
// by its address in brackets, entities are decoded, script and style are dropped with their content, comments and
// declarations are dropped, other tags are left out with their text kept, and runs of blank lines become one. It reads
// the input once from start to end, so any input, malformed or very long, takes linear time; it never throws on
// content.
internal static class HtmlToText
{
    private const int MaximumEntityNameLength = 32;

    private static readonly HashSet<string> BlockElements = new(
    [
        "address", "article", "aside", "blockquote", "caption", "center", "dd", "details", "dialog", "dir", "div", "dl",
        "dt", "fieldset", "figcaption", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr",
        "main", "menu", "nav", "ol", "p", "pre", "section", "summary", "table", "tbody", "tfoot", "thead", "tr", "ul",
    ], StringComparer.Ordinal);

    private static readonly string[] DroppedElements = ["script", "style"];

    public static string Convert(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var output = new Output();
        var links = new Stack<(string? Address, int Visible)>();
        var i = 0;
        while (i < html.Length)
        {
            var open = html.IndexOf('<', i);
            var textEnd = open < 0 ? html.Length : open;
            if (textEnd > i)
            {
                output.Text(Decode(html, i, textEnd));
            }

            if (open < 0)
            {
                break;
            }

            i = open;
            if (string.CompareOrdinal(html, i, "<!--", 0, 4) == 0)
            {
                // A comment; one that never ends hides the rest, as in a browser.
                var end = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                if (end < 0)
                {
                    break;
                }

                i = end + 3;
                continue;
            }

            if (i + 1 < html.Length && html[i + 1] is '!' or '?')
            {
                // A declaration such as <!DOCTYPE html>, or a processing instruction.
                var end = html.IndexOf('>', i + 2);
                if (end < 0)
                {
                    break;
                }

                i = end + 1;
                continue;
            }

            var read = Tag.Read(html, i, out var tag);
            if (read == TagRead.NotATag)
            {
                output.Text("<");
                i++;
                continue;
            }

            if (read == TagRead.Unterminated)
            {
                // No tag end follows. Without a ">" in the rest, the rest is text, read once. With one, a quoted value
                // that never closes has swallowed it, and the rest may hold whole tags: a browser shows nothing of it.
                if (html.IndexOf('>', i) < 0)
                {
                    output.Text(Decode(html, i, html.Length));
                }

                break;
            }

            i = tag.End;
            HandleTag(tag, output, links);

            if (!tag.IsClose && Array.IndexOf(DroppedElements, tag.Name) >= 0)
            {
                // Script and style end only at their own closing tag; without one they hide the rest.
                var close = html.IndexOf("</" + tag.Name, i, StringComparison.OrdinalIgnoreCase);
                if (close < 0)
                {
                    break;
                }

                i = close;
            }
        }

        return MirrorText.PlainText(MirrorText.JoinLines(output.ToString(), trimStart: true)) ?? string.Empty;
    }

    private static void HandleTag(Tag tag, Output output, Stack<(string? Address, int Visible)> links)
    {
        switch (tag.Name)
        {
            case "br":
                output.LineBreak();
                break;
            case "li":
                output.BlockBreak();
                if (!tag.IsClose)
                {
                    output.Bullet();
                }

                break;
            case "td" or "th":
                output.Space();
                break;
            case "a" when !tag.IsClose:
                links.Push((MirrorText.SingleLine(tag.Address is null ? null : Decode(tag.Address, 0, tag.Address.Length)), output.Visible));
                break;
            case "a":
                if (links.Count > 0)
                {
                    var (address, visible) = links.Pop();
                    if (address is not null)
                    {
                        if (output.Visible == visible)
                        {
                            output.Text(address);
                        }
                        else if (!output.EndsWithOnly(address, output.Visible - visible))
                        {
                            output.Space();
                            output.Text("(" + address + ")");
                        }
                    }
                }

                break;
            default:
                if (BlockElements.Contains(tag.Name))
                {
                    output.BlockBreak();
                }

                break;
        }
    }

    // Decodes the character references in a part of the text: numeric ones in decimal or hexadecimal, and named ones
    // that end with a semicolon. A numeric reference to no character (zero, a surrogate, beyond U+10FFFF) is U+FFFD;
    // anything that does not read as a reference stays as it is.
    private static string Decode(string text, int start, int end)
    {
        var amp = text.IndexOf('&', start, end - start);
        if (amp < 0)
        {
            return text[start..end];
        }

        var builder = new StringBuilder(end - start);
        var i = start;
        while (i < end)
        {
            var c = text[i];
            if (c != '&')
            {
                builder.Append(c);
                i++;
            }
            else if (i + 1 < end && text[i + 1] == '#')
            {
                i = DecodeNumeric(text, i, end, builder);
            }
            else
            {
                i = DecodeNamed(text, i, end, builder);
            }
        }

        return builder.ToString();
    }

    private static int DecodeNumeric(string text, int amp, int end, StringBuilder builder)
    {
        var i = amp + 2;
        var hex = i < end && text[i] is 'x' or 'X';
        if (hex)
        {
            i++;
        }

        var digitsStart = i;
        var value = 0L;
        while (i < end && (hex ? char.IsAsciiHexDigit(text[i]) : char.IsAsciiDigit(text[i])))
        {
            // Past U+10FFFF the value no longer matters, only that it is too large.
            value = Math.Min((value * (hex ? 16 : 10)) + HexValue(text[i]), 0x110000);
            i++;
        }

        if (i == digitsStart)
        {
            builder.Append('&');
            return amp + 1;
        }

        if (i < end && text[i] == ';')
        {
            i++;
        }

        builder.Append(value is 0 or > 0x10FFFF or (>= 0xD800 and <= 0xDFFF) ? "\uFFFD" : char.ConvertFromUtf32((int)value));
        return i;
    }

    // The value of an ASCII digit or hexadecimal letter.
    private static int HexValue(char digit) => digit <= '9' ? digit - '0' : (digit | 0x20) - 'a' + 10;

    private static int DecodeNamed(string text, int amp, int end, StringBuilder builder)
    {
        var i = amp + 1;
        while (i < end && i - amp - 1 < MaximumEntityNameLength && char.IsAsciiLetterOrDigit(text[i]))
        {
            i++;
        }

        if (i > amp + 1 && i < end && text[i] == ';')
        {
            var reference = text[amp..(i + 1)];
            var decoded = reference == "&apos;" ? "'" : WebUtility.HtmlDecode(reference);
            if (!string.Equals(decoded, reference, StringComparison.Ordinal))
            {
                builder.Append(decoded);
                return i + 1;
            }
        }

        builder.Append('&');
        return amp + 1;
    }

    private enum TagRead
    {
        Tag,
        NotATag,
        Unterminated,
    }

    // A start or end tag: its name in lower case, and for a start tag its href.
    private readonly record struct Tag(string Name, bool IsClose, string? Address, int End)
    {
        public static TagRead Read(string html, int open, out Tag tag)
        {
            tag = default;
            var i = open + 1;
            var isClose = i < html.Length && html[i] == '/';
            if (isClose)
            {
                i++;
            }

            if (i >= html.Length || !char.IsAsciiLetter(html[i]))
            {
                return TagRead.NotATag;
            }

            var nameStart = i;
            while (i < html.Length && (char.IsAsciiLetterOrDigit(html[i]) || html[i] is '-' or ':'))
            {
                i++;
            }

            var name = html[nameStart..i].ToLowerInvariant();
            string? address = null;
            while (true)
            {
                while (i < html.Length && (char.IsWhiteSpace(html[i]) || html[i] == '/'))
                {
                    i++;
                }

                if (i >= html.Length)
                {
                    return TagRead.Unterminated;
                }

                if (html[i] == '>')
                {
                    tag = new Tag(name, isClose, address, i + 1);
                    return TagRead.Tag;
                }

                // An attribute: a name, and a value after "=" that may be quoted.
                var attributeStart = i;
                i++;
                while (i < html.Length && !char.IsWhiteSpace(html[i]) && html[i] is not ('/' or '>' or '='))
                {
                    i++;
                }

                var attribute = html.AsSpan(attributeStart, i - attributeStart);
                while (i < html.Length && char.IsWhiteSpace(html[i]))
                {
                    i++;
                }

                if (i >= html.Length || html[i] != '=')
                {
                    continue;
                }

                i++;
                while (i < html.Length && char.IsWhiteSpace(html[i]))
                {
                    i++;
                }

                string value;
                if (i < html.Length && html[i] is '"' or '\'')
                {
                    var close = html.IndexOf(html[i], i + 1);
                    if (close < 0)
                    {
                        return TagRead.Unterminated;
                    }

                    value = html[(i + 1)..close];
                    i = close + 1;
                }
                else
                {
                    var valueStart = i;
                    while (i < html.Length && !char.IsWhiteSpace(html[i]) && html[i] != '>')
                    {
                        i++;
                    }

                    value = html[valueStart..i];
                }

                if (address is null && !isClose && attribute.Equals("href", StringComparison.OrdinalIgnoreCase))
                {
                    address = value;
                }
            }
        }
    }

    // The text as it is written: white space from the markup collapses to one space, never at the start of a line;
    // a non-breaking space stays.
    private sealed class Output
    {
        private readonly StringBuilder _builder = new();
        private bool _spacePending;

        // True from a list item's "- " until text follows, so a block inside the item does not break after the dash.
        private bool _afterBullet;

        // The number of characters written that are not white space, and the index of the last of them.
        private int _lastVisible = -1;

        public int Visible { get; private set; }

        public void Text(string text)
        {
            foreach (var c in text)
            {
                if (c == '\u00A0')
                {
                    Flush();
                    Append(' ');
                }
                else if (char.IsWhiteSpace(c) || char.IsControl(c))
                {
                    _spacePending = true;
                }
                else
                {
                    Flush();
                    Append(c);
                }
            }
        }

        public void Space() => _spacePending = true;

        public void BlockBreak()
        {
            _spacePending = false;
            if (_builder.Length > 0 && _builder[^1] != '\n' && !_afterBullet)
            {
                Append('\n');
            }
        }

        public void LineBreak()
        {
            _spacePending = false;
            _afterBullet = false;
            Append('\n');
        }

        // An empty item before this one keeps its dash for this one.
        public void Bullet()
        {
            if (_afterBullet)
            {
                return;
            }

            Append('-');
            Append(' ');
            _afterBullet = true;
        }

        // True when the text, with white space at both ends trimmed, is the given text, which starts and ends with a
        // character that is not white space, and holds exactly the given number of such characters. Reads only as far
        // back as the text is long, so the end of each link costs the length of its address, not of its content.
        public bool EndsWithOnly(string text, int visible)
        {
            var start = _lastVisible - text.Length + 1;
            if (start < 0)
            {
                return false;
            }

            var count = 0;
            for (var i = 0; i < text.Length; i++)
            {
                var c = _builder[start + i];
                if (c != text[i])
                {
                    return false;
                }

                count += char.IsWhiteSpace(c) ? 0 : 1;
            }

            return count == visible;
        }

        public override string ToString() => _builder.ToString();

        private void Flush()
        {
            _afterBullet = false;
            if (_spacePending && _builder.Length > 0 && _builder[^1] is not ('\n' or ' '))
            {
                Append(' ');
            }

            _spacePending = false;
        }

        private void Append(char c)
        {
            if (!char.IsWhiteSpace(c))
            {
                Visible++;
                _lastVisible = _builder.Length;
            }

            _builder.Append(c);
        }
    }
}

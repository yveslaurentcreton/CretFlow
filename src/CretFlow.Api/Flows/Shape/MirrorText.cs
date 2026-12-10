using System.Globalization;
using System.Text;

namespace CretFlow.Api.Flows.Shape;

// Text rules for what a mirror carries. Source text may hold anything a .NET string can: line breaks, control
// characters, half of a surrogate pair. Every rule here takes linear time and gives well-formed text: a lone surrogate
// becomes U+FFFD, so the text encodes to UTF-8 and JSON the same way on every machine.
internal static class MirrorText
{
    // REQ-034: Google documents no limit; a description is cut at 8,000 characters (UTF-16 code units, which never
    // count fewer than Google's characters), the note included.
    public const int DescriptionMaximumLength = 8_000;
    public const string ShortenedNote = "(shortened by CretFlow)";

    private const char Replacement = '\uFFFD';

    // One trimmed line: every run of white space that holds a line break or a control character becomes one space.
    // Null when nothing but white space is left.
    public static string? SingleLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var builder = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            if (IsSpaceOrBreak(text[i]))
            {
                var start = i;
                var hasBreak = false;
                while (i < text.Length && IsSpaceOrBreak(text[i]))
                {
                    hasBreak |= !IsPlainSpace(text[i]);
                    i++;
                }

                if (hasBreak)
                {
                    builder.Append(' ');
                }
                else
                {
                    builder.Append(text, start, i - start);
                }
            }
            else
            {
                i = AppendWellFormed(builder, text, i);
            }
        }

        var line = builder.ToString().Trim();
        return line.Length == 0 ? null : line;
    }

    // Plain text with "\n" as its only line break: CR LF, CR, NEL and the Unicode line and paragraph separators become
    // "\n", a tab or any other control character a space, white space at line ends is dropped, runs of blank lines
    // become one, and blank lines at the start and the end go. Null when nothing but white space is left.
    public static string? PlainText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var builder = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\r')
            {
                builder.Append('\n');
                i += i + 1 < text.Length && text[i + 1] == '\n' ? 2 : 1;
            }
            else if (c is '\n' or '\u0085' or '\u2028' or '\u2029')
            {
                builder.Append('\n');
                i++;
            }
            else if (char.IsControl(c))
            {
                builder.Append(' ');
                i++;
            }
            else
            {
                i = AppendWellFormed(builder, text, i);
            }
        }

        return JoinLines(builder.ToString(), trimStart: false);
    }

    // Cuts a description longer than the maximum so that, with the note on its own last line, it is exactly at most
    // the maximum. The cut falls on a boundary between user-perceived characters, so it never splits a surrogate pair
    // or a base character from its combining marks.
    public static string Cut(string description)
    {
        ArgumentNullException.ThrowIfNull(description);
        if (description.Length <= DescriptionMaximumLength)
        {
            return description;
        }

        var available = DescriptionMaximumLength - ShortenedNote.Length - 1;
        var span = description.AsSpan();
        var end = 0;
        while (end < available)
        {
            var next = end + StringInfo.GetNextTextElementLength(span[end..]);
            if (next > available)
            {
                break;
            }

            end = next;
        }

        return string.Concat(span[..end].TrimEnd(), "\n", ShortenedNote);
    }

    // The text with each lone surrogate replaced by U+FFFD, and nothing else changed.
    public static string WellFormed(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!text.AsSpan().ContainsAnyInRange('\uD800', '\uDFFF'))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length;)
        {
            i = AppendWellFormed(builder, text, i);
        }

        return builder.ToString();
    }

    // Splits on "\n", trims each line's end (and start when asked), keeps at most one blank line in a row, and drops
    // blank lines at both ends. Null when no line has text.
    internal static string? JoinLines(string text, bool trimStart)
    {
        var builder = new StringBuilder(text.Length);
        var blankPending = false;
        foreach (var range in text.AsSpan().Split('\n'))
        {
            var line = text.AsSpan(range).TrimEnd();
            if (trimStart)
            {
                line = line.TrimStart();
            }

            if (line.IsEmpty)
            {
                blankPending = builder.Length > 0;
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append(blankPending ? "\n\n" : "\n");
            }

            builder.Append(line);
            blankPending = false;
        }

        return builder.Length == 0 ? null : builder.ToString();
    }

    // Appends the character at the index, or the surrogate pair that starts there; a lone surrogate becomes U+FFFD.
    // Returns the index after what it read.
    internal static int AppendWellFormed(StringBuilder builder, string text, int index)
    {
        var c = text[index];
        if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
        {
            builder.Append(c).Append(text[index + 1]);
            return index + 2;
        }

        builder.Append(char.IsSurrogate(c) ? Replacement : c);
        return index + 1;
    }

    private static bool IsSpaceOrBreak(char c) => char.IsWhiteSpace(c) || char.IsControl(c);

    private static bool IsPlainSpace(char c) => char.IsWhiteSpace(c) && !char.IsControl(c) && c is not ('\u2028' or '\u2029');
}

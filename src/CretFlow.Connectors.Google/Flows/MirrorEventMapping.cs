using System.Text;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Google.Events;

namespace CretFlow.Connectors.Google.Flows;

// A shaped mirror as the Google event CretFlow writes: its own id of the generation, the tags cf.flow and cf.src, and the
// reminders of the action's own setting (the shape leaves them to the action). Google renders HTML in a description
// (research section 10), while the shape's description is plain text: '&', '<' and '>' are escaped, line breaks are
// kept, so nothing the source wrote reaches Google as markup. Title and location are plain text fields in Google and
// are sent as they are. The content hash is not touched: it stays the shape's, over the plain text.
public static class MirrorEventMapping
{
    public static GoogleEventBody ToBody(Guid flowId, string sourceKey, int generation, MirrorEvent mirror, ReminderMode reminders)
    {
        ArgumentNullException.ThrowIfNull(mirror);
        return new GoogleEventBody
        {
            Id = MirrorEventId.For(flowId, sourceKey, generation),
            Title = mirror.Title,
            Start = Time(mirror.Start),
            End = Time(mirror.End),
            Transparency = mirror.Transparency == Transparency.Transparent ? GoogleTransparency.Transparent : GoogleTransparency.Opaque,
            Visibility = mirror.Visibility == Visibility.Private ? GoogleVisibility.Private : GoogleVisibility.Default,
            Location = mirror.Location,
            Description = EscapeDescription(mirror.Description),
            SourceUrl = SourceUrl(mirror.SourceUrl),
            Reminders = reminders == ReminderMode.CalendarDefault ? GoogleEventReminders.CalendarDefault : GoogleEventReminders.None,
            Tags = MirrorTags.ForMirror(flowId, sourceKey),
        };
    }

    // '&' first, so that an escape is never escaped twice. Line breaks stay as they are.
    public static string? EscapeDescription(string? description)
    {
        if (description is null || description.AsSpan().IndexOfAny('&', '<', '>') < 0)
        {
            return description;
        }

        var escaped = new StringBuilder(description.Length + 32);
        foreach (var character in description)
        {
            switch (character)
            {
                case '&':
                    escaped.Append("&amp;");
                    break;
                case '<':
                    escaped.Append("&lt;");
                    break;
                case '>':
                    escaped.Append("&gt;");
                    break;
                default:
                    escaped.Append(character);
                    break;
            }
        }

        return escaped.ToString();
    }

    // The start or end of a link: a date is its midnight in UTC.
    public static DateTime Utc(MirrorTime time)
    {
        ArgumentNullException.ThrowIfNull(time);
        return time.Utc ?? DateTime.SpecifyKind(time.Date!.Value.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
    }

    private static GoogleEventTime Time(MirrorTime time) => time.Date is { } date ? GoogleEventTime.OnDate(date) : GoogleEventTime.At(time.Utc!.Value);

    // The shape gives an https address; anything else is left out rather than refused, since source.url is optional.
    private static Uri? SourceUrl(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var url) && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp) ? url : null;
}

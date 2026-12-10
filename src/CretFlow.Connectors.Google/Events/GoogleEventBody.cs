using System.Text;

namespace CretFlow.Connectors.Google.Events;

public enum GoogleTransparency
{
    Opaque,
    Transparent,
}

public enum GoogleVisibility
{
    Default,
    Public,
    Private,
}

// None is useDefault false without overrides (REQ-035's default); CalendarDefault is the calendar's own reminders.
public enum GoogleEventReminders
{
    None,
    CalendarDefault,
}

// A start or an end: a UTC time for a timed event, or a date for an all-day event, whose end date is exclusive.
public sealed record GoogleEventTime
{
    private GoogleEventTime(DateTime? dateTimeUtc, DateOnly? date)
    {
        DateTimeUtc = dateTimeUtc;
        Date = date;
    }

    public DateTime? DateTimeUtc { get; }

    public DateOnly? Date { get; }

    public bool IsAllDay => Date is not null;

    public static GoogleEventTime At(DateTime utc) =>
        utc.Kind == DateTimeKind.Utc ? new GoogleEventTime(utc, date: null) : throw new ArgumentException("The time is in UTC.", nameof(utc));

    public static GoogleEventTime OnDate(DateOnly date) => new(dateTimeUtc: null, date);
}

// The whole event CretFlow writes: events.update replaces every field, so what is not here is cleared. A mirror never
// carries attendees, so this type has no member for them (REQ-035). The tags are checked when the body is made. Its text
// form shows the id only: the title, location and description are private calendar content.
public sealed record GoogleEventBody
{
    private readonly string _id = "";
    private readonly IReadOnlyDictionary<string, string> _tags = new Dictionary<string, string>();
    private readonly Uri? _sourceUrl;

    public required string Id
    {
        get => _id;
        init => _id = MirrorEventId.IsValidEventId(value) ? value : throw new ArgumentException("An event id has 5 to 1,024 characters from 0-9 and a-v.", nameof(Id));
    }

    public required string Title { get; init; }

    public required GoogleEventTime Start { get; init; }

    // Of the same kind as Start, both times or both dates; the client refuses a body that mixes them.
    public required GoogleEventTime End { get; init; }

    public GoogleTransparency Transparency { get; init; } = GoogleTransparency.Opaque;

    public GoogleVisibility Visibility { get; init; } = GoogleVisibility.Default;

    public string? Location { get; init; }

    public string? Description { get; init; }

    // Google's source.url, which must be http or https.
    public Uri? SourceUrl
    {
        get => _sourceUrl;
        init => _sourceUrl = value is null || (value.IsAbsoluteUri && (value.Scheme == Uri.UriSchemeHttps || value.Scheme == Uri.UriSchemeHttp))
            ? value
            : throw new ArgumentException("A source URL is an absolute http or https address.", nameof(SourceUrl));
    }

    public GoogleEventReminders Reminders { get; init; } = GoogleEventReminders.None;

    // extendedProperties.private: MirrorTags.ForMirror or MirrorTags.ForMarker.
    public required IReadOnlyDictionary<string, string> Tags
    {
        get => _tags;
        init
        {
            MirrorTags.Validate(value);
            _tags = value;
        }
    }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Id = ").Append(Id);
        return true;
    }
}

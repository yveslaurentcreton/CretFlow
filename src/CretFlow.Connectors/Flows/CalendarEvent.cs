namespace CretFlow.Connectors.Flows;

// A source event in provider-neutral form: everything the shape processor may map, and nothing else.
public sealed record CalendarEvent
{
    public required string SourceKey { get; init; }

    // The series the event is an occurrence or exception of; null for a single event.
    public string? SeriesId { get; init; }

    // Null when the provider sent none.
    public string? ChangeKey { get; init; }

    public string? Subject { get; init; }

    public required DateTime StartUtc { get; init; }

    public required DateTime EndUtc { get; init; }

    public bool IsAllDay { get; init; }

    public ShowAs ShowAs { get; init; } = ShowAs.Busy;

    public Sensitivity Sensitivity { get; init; } = Sensitivity.Normal;

    public ResponseStatus ResponseStatus { get; init; } = ResponseStatus.None;

    public bool IsOrganizer { get; init; }

    public bool ResponseRequested { get; init; }

    public bool IsCancelled { get; init; }

    public string? LocationDisplayName { get; init; }

    public string? JoinUrl { get; init; }

    public string? OrganizerName { get; init; }

    public int AttendeeCount { get; init; }

    public bool HideAttendees { get; init; }

    // Null when the provider sent none, as under Calendars.ReadBasic; the shape uses it only at detail level "full".
    public EventBody? Body { get; init; }

    // Names the type only: an event's content never reaches a log or an exception message.
    public override string ToString() => nameof(CalendarEvent);
}

public sealed record EventBody(string Content, BodyContentType ContentType)
{
    public override string ToString() => nameof(EventBody);
}

public enum BodyContentType
{
    Text,
    Html,
}

public enum ShowAs
{
    Free,
    Tentative,
    Busy,
    Oof,
    WorkingElsewhere,
    Unknown,
}

public enum Sensitivity
{
    Normal,
    Personal,
    Private,
    Confidential,
}

// The owner's own response to the event.
public enum ResponseStatus
{
    None,
    Organizer,
    TentativelyAccepted,
    Accepted,
    Declined,
    NotResponded,
}

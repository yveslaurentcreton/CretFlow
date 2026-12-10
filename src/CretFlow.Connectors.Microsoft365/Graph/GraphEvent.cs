namespace CretFlow.Connectors.Microsoft365.Graph;

public enum GraphEventType
{
    Unknown,
    SingleInstance,
    Occurrence,
    Exception,
    SeriesMaster,
}

// An event as Graph sent it, read under Prefer: outlook.timezone="UTC". Each detail is null when Graph sent no such
// member: a stub of a plain occurrence carries only the id, the type, the series id and the times. The details are
// private calendar content, so ToString shows the id's presence and the type only.
public sealed record GraphEvent
{
    public required string Id { get; init; }

    public required GraphEventType Type { get; init; }

    public string? SeriesMasterId { get; init; }

    public string? ChangeKey { get; init; }

    // The date and time as Graph wrote them, in UTC; for an all-day event the date part is the shape's concern.
    public required DateTime StartUtc { get; init; }

    public required DateTime EndUtc { get; init; }

    public bool? IsAllDay { get; init; }

    public string? Subject { get; init; }

    public string? ShowAs { get; init; }

    public string? Sensitivity { get; init; }

    // responseStatus.response: none, organizer, tentativelyAccepted, accepted, declined or notResponded.
    public string? Response { get; init; }

    public bool? IsOrganizer { get; init; }

    public bool? ResponseRequested { get; init; }

    public bool? IsCancelled { get; init; }

    // location.displayName.
    public string? Location { get; init; }

    // onlineMeeting.joinUrl.
    public string? OnlineMeetingJoinUrl { get; init; }

    // organizer.emailAddress.name.
    public string? OrganizerName { get; init; }

    public int? AttendeeCount { get; init; }

    public bool? HideAttendees { get; init; }

    // body.contentType: text or html.
    public string? BodyContentType { get; init; }

    public string? BodyContent { get; init; }

    // False for the stub that the delta is reported to send for a plain occurrence.
    public bool HasDetails => Subject is not null || ShowAs is not null;

    public override string ToString() => $"{nameof(GraphEvent)} {{ Type = {Type}, HasDetails = {HasDetails} }}";
}

using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Microsoft365.Graph;

namespace CretFlow.Connectors.Microsoft365.Flows;

// A Graph event with its details as the provider-neutral CalendarEvent: the immutable id is the source key, the series
// master's id the series id, and the body is passed on only when Graph sent one (not under Calendars.ReadBasic). A
// detail Graph did not send takes the value an event without it has; an unknown sensitivity counts as private, so an
// event is never shown more openly than Outlook shows it.
public static class GraphEventMapping
{
    public static CalendarEvent ToCalendarEvent(GraphEvent graphEvent)
    {
        ArgumentNullException.ThrowIfNull(graphEvent);
        return new CalendarEvent
        {
            SourceKey = graphEvent.Id,
            SeriesId = graphEvent.SeriesMasterId,
            ChangeKey = graphEvent.ChangeKey,
            Subject = graphEvent.Subject,
            StartUtc = DateTime.SpecifyKind(graphEvent.StartUtc, DateTimeKind.Utc),
            EndUtc = DateTime.SpecifyKind(graphEvent.EndUtc, DateTimeKind.Utc),
            IsAllDay = graphEvent.IsAllDay ?? false,
            ShowAs = ShowAsOf(graphEvent.ShowAs),
            Sensitivity = SensitivityOf(graphEvent.Sensitivity),
            ResponseStatus = ResponseOf(graphEvent.Response),
            IsOrganizer = graphEvent.IsOrganizer ?? false,
            ResponseRequested = graphEvent.ResponseRequested ?? false,
            IsCancelled = graphEvent.IsCancelled ?? false,
            LocationDisplayName = string.IsNullOrEmpty(graphEvent.Location) ? null : graphEvent.Location,
            JoinUrl = graphEvent.OnlineMeetingJoinUrl,
            OrganizerName = graphEvent.OrganizerName,
            AttendeeCount = graphEvent.AttendeeCount ?? 0,
            HideAttendees = graphEvent.HideAttendees ?? false,
            Body = graphEvent.BodyContent is { } content
                ? new EventBody(content, string.Equals(graphEvent.BodyContentType, "html", StringComparison.OrdinalIgnoreCase) ? BodyContentType.Html : BodyContentType.Text)
                : null,
        };
    }

    private static ShowAs ShowAsOf(string? value) => value switch
    {
        null => ShowAs.Busy,
        "free" => ShowAs.Free,
        "tentative" => ShowAs.Tentative,
        "busy" => ShowAs.Busy,
        "oof" => ShowAs.Oof,
        "workingElsewhere" => ShowAs.WorkingElsewhere,
        _ => ShowAs.Unknown,
    };

    private static Sensitivity SensitivityOf(string? value) => value switch
    {
        null or "normal" => Sensitivity.Normal,
        "personal" => Sensitivity.Personal,
        "confidential" => Sensitivity.Confidential,
        _ => Sensitivity.Private,
    };

    private static ResponseStatus ResponseOf(string? value) => value switch
    {
        "organizer" => ResponseStatus.Organizer,
        "tentativelyAccepted" => ResponseStatus.TentativelyAccepted,
        "accepted" => ResponseStatus.Accepted,
        "declined" => ResponseStatus.Declined,
        "notResponded" => ResponseStatus.NotResponded,
        _ => ResponseStatus.None,
    };
}

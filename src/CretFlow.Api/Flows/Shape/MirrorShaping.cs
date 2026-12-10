using System.Globalization;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Flows.Shape;

// The mapping of one source event to its mirror (REQ-029 to REQ-035, DEC-006). Pure: the same event and settings give
// the same result on any machine, whatever its culture, time zone or clock. What a mirror may carry is decided here
// and nowhere else: the detail level, the masking of private appointments and the settings.
internal static class MirrorShaping
{
    public const string BusyTitle = "Busy";
    public const string PrivateTitle = "Private appointment";
    public const string NoTitle = "(no title)";
    public const string OrganizerLabel = "Organizer: ";
    public const string OpenInOutlookLabel = "Open in Outlook: ";

    // REQ-034: built from the immutable id, because webLink opens only older versions of Outlook on the web.
    public const string OutlookItemAddress = "https://outlook.office365.com/calendar/item/";

    private static readonly TimeSpan HalfDay = TimeSpan.FromHours(12);

    public static ShapeResult Shape(CalendarEvent source, CalendarShapeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(settings);

        if (source.IsCancelled)
        {
            return new FilteredOut(FilterReason.Cancelled);
        }

        if (source.ResponseStatus == ResponseStatus.Declined && !settings.MirrorDeclined)
        {
            return new FilteredOut(FilterReason.Declined);
        }

        var masked = source.Sensitivity is Sensitivity.Private or Sensitivity.Confidential;
        if (masked && settings.PrivateAppointments == PrivateAppointments.Skip)
        {
            return new FilteredOut(FilterReason.Private);
        }

        var busyOnly = settings.DetailLevel == DetailLevel.BusyOnly;
        var mark = MarkOf(source);

        // Busy only titles every mirror "Busy" (REQ-032); otherwise a masked appointment is "Private appointment".
        var text = busyOnly ? BusyTitle : masked ? PrivateTitle : MirrorText.SingleLine(source.Subject) ?? NoTitle;
        var title = mark == MirrorMark.None ? text : MarkText(mark, settings) + " " + text;
        var outlookLink = OutlookItemAddress + Uri.EscapeDataString(MirrorText.WellFormed(source.SourceKey));
        var location = masked || busyOnly ? null : MirrorText.SingleLine(source.LocationDisplayName);
        var (start, end) = Times(source);

        var mirror = new MirrorEvent
        {
            Title = title,
            Start = start,
            End = end,
            Transparency = source.ShowAs is ShowAs.Free or ShowAs.WorkingElsewhere ? Transparency.Transparent : Transparency.Opaque,
            Visibility = masked ? Visibility.Private : Visibility.Default,
            Location = location ?? (masked || busyOnly ? null : MirrorText.SingleLine(source.JoinUrl)),
            Description = masked ? null : busyOnly ? OpenInOutlookLabel + outlookLink : Description(source, settings, outlookLink),
            SourceUrl = outlookLink,

            // The shape has no reminder setting: the mirror action's "reminders" setting decides (S-047).
            Reminders = ReminderMode.None,

            // What a run item may keep (REQ-049, REQ-058): the title without its mark, which Mark and ResponseState
            // carry, and the location only when it is the source's location, never a join link.
            RecordedTitle = busyOnly ? null : text,
            RecordedLocation = location,
            ResponseState = source.ResponseStatus,
            Mark = mark,
            ContentHash = string.Empty,
        };

        return mirror with { ContentHash = MirrorContentHash.Compute(mirror) };
    }

    // The mark a mirror's title starts with (REQ-029, REQ-030). Declined is reached only when declined meetings are
    // mirrored; the filter has dropped them otherwise.
    public static MirrorMark MarkOf(CalendarEvent source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.ResponseStatus switch
        {
            ResponseStatus.NotResponded or ResponseStatus.None when !source.IsOrganizer && source.ResponseRequested => MirrorMark.Unanswered,
            ResponseStatus.TentativelyAccepted => MirrorMark.Tentative,
            ResponseStatus.Declined => MirrorMark.Declined,
            _ => MirrorMark.None,
        };
    }

    // The date of the UTC midnight nearest to the time; noon goes to the following midnight. Graph gives an all-day
    // event either at midnight UTC or, it may be, at the mailbox zone's midnight converted to UTC: both give the same
    // date for every zone from UTC-11:59 to UTC+12 (REQ-033; S-029's live check decides whether the rule stays).
    public static DateOnly AllDayDate(DateTime time) =>
        DateOnly.FromDateTime(time > DateTime.MaxValue - HalfDay ? time : time + HalfDay);

    private static (MirrorTime Start, MirrorTime End) Times(CalendarEvent source)
    {
        if (!source.IsAllDay)
        {
            // The source gives UTC; a time without that kind is read as UTC, never converted with the machine's zone.
            return (MirrorTime.At(DateTime.SpecifyKind(source.StartUtc, DateTimeKind.Utc)), MirrorTime.At(DateTime.SpecifyKind(source.EndUtc, DateTimeKind.Utc)));
        }

        // Google's end date is exclusive, as Graph's end is the next midnight: no day is added. An end that does not
        // fall after the start still covers the start's day.
        var startDate = AllDayDate(source.StartUtc);
        var endDate = AllDayDate(source.EndUtc);
        return (MirrorTime.On(startDate), MirrorTime.On(endDate > startDate ? endDate : startDate.AddDays(1)));
    }

    // REQ-034, in this order: the join link, the organizer, the attendee summary, the "Open in Outlook" link, and at
    // level "full" the body as plain text after a blank line; cut at 8,000 characters.
    private static string Description(CalendarEvent source, CalendarShapeSettings settings, string outlookLink)
    {
        var lines = new List<string>(4);
        if (MirrorText.SingleLine(source.JoinUrl) is { } joinUrl)
        {
            lines.Add(joinUrl);
        }

        if (MirrorText.SingleLine(source.OrganizerName) is { } organizer)
        {
            lines.Add(OrganizerLabel + organizer);
        }

        if (!source.HideAttendees && source.AttendeeCount > 0)
        {
            lines.Add(source.AttendeeCount == 1 ? "1 attendee" : source.AttendeeCount.ToString(CultureInfo.InvariantCulture) + " attendees");
        }

        lines.Add(OpenInOutlookLabel + outlookLink);
        var description = string.Join('\n', lines);

        if (settings.DetailLevel == DetailLevel.Full && Body(source.Body) is { } body)
        {
            description += "\n\n" + body;
        }

        return MirrorText.Cut(description);
    }

    // The body as plain text. An HTML body is always converted: the Prefer header for text bodies is not documented
    // for delta, so it is never asked for.
    private static string? Body(EventBody? body) => body switch
    {
        null => null,
        { ContentType: BodyContentType.Html } => MirrorText.PlainText(HtmlToText.Convert(body.Content ?? string.Empty)),
        _ => MirrorText.PlainText(body.Content),
    };

    private static string MarkText(MirrorMark mark, CalendarShapeSettings settings) => mark switch
    {
        MirrorMark.Unanswered => settings.UnansweredMark,
        MirrorMark.Tentative => settings.TentativeMark,
        _ => settings.DeclinedMark,
    };
}

using System.Text.Json;
using CretFlow.Api.Flows.Shape;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Tests.Shape;

// Synthetic source events and settings for the shape's rules, written from scratch with sample values only.
internal static class ShapeFixtures
{
    public const string SourceKey = "00000000-0000-0000-0000-000000000001";
    public const string Subject = "Contoso quarterly review";
    public const string Location = "Fabrikam office, room 4";
    public const string Organizer = "Robin Sample";
    public const string JoinUrl = "https://meet.contoso.example/join/00000000-0000-0000-0000-000000000002";
    public const string BodyText = "Agenda prepared by Alex Example";

    // Monday 11 January 2027, 09:00 to 10:00 UTC.
    public static readonly DateTime Start = new(2027, 1, 11, 9, 0, 0, DateTimeKind.Utc);

    // A meeting of Robin Sample's that the owner accepted, with a location, a join link and four attendees.
    public static CalendarEvent Meeting() => new()
    {
        SourceKey = SourceKey,
        ChangeKey = "change-0001",
        Subject = Subject,
        StartUtc = Start,
        EndUtc = Start.AddHours(1),
        ShowAs = ShowAs.Busy,
        Sensitivity = Sensitivity.Normal,
        ResponseStatus = ResponseStatus.Accepted,
        IsOrganizer = false,
        ResponseRequested = true,
        LocationDisplayName = Location,
        JoinUrl = JoinUrl,
        OrganizerName = Organizer,
        AttendeeCount = 4,
        Body = new EventBody(BodyText, BodyContentType.Text),
    };

    // An invitation of Robin Sample's that the owner has not answered.
    public static CalendarEvent Invitation() => Meeting() with { ResponseStatus = ResponseStatus.NotResponded };

    // An appointment the owner organized himself.
    public static CalendarEvent OwnMeeting() => Meeting() with { ResponseStatus = ResponseStatus.Organizer, IsOrganizer = true, OrganizerName = "Alex Example" };

    public static string OutlookLink => MirrorShaping.OutlookItemAddress + SourceKey;

    public static JsonElement ShapeSettings(
        string detailLevel = CalendarShapeSettings.TitleTimeLocation,
        string unanswered = "[?]",
        string tentative = "[~]",
        string declined = "[x]",
        bool mirrorDeclined = false,
        string privateAppointments = CalendarShapeSettings.Mask)
    {
        var settings = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            [CalendarShapeSettings.DetailLevelName] = detailLevel,
            [CalendarShapeSettings.MarksName] = new Dictionary<string, string>
            {
                [CalendarShapeSettings.UnansweredName] = unanswered,
                [CalendarShapeSettings.TentativeName] = tentative,
                [CalendarShapeSettings.DeclinedName] = declined,
            },
            [CalendarShapeSettings.MirrorDeclinedName] = mirrorDeclined,
            [CalendarShapeSettings.PrivateAppointmentsName] = privateAppointments,
        });
        Assert.Empty(new CalendarShapeNodeType().Validate(settings));
        return settings;
    }

    public static ShapeResult ShapeOf(CalendarEvent source, JsonElement? settings = null) =>
        new CalendarShapeNodeType().Shape(new SourceUpsert(source.SourceKey, source), settings ?? new CalendarShapeNodeType().DefaultSettings);

    public static MirrorEvent Mirror(CalendarEvent source, JsonElement? settings = null) => Assert.IsType<MirrorEvent>(ShapeOf(source, settings));

    // Every text of a mirror that reaches Google or a run item.
    public static IEnumerable<string> Texts(MirrorEvent mirror) =>
        new[] { mirror.Title, mirror.Location, mirror.Description, mirror.SourceUrl, mirror.RecordedTitle, mirror.RecordedLocation }.OfType<string>();
}

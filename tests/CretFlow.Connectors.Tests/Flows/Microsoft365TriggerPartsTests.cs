using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Microsoft365.Flows;
using CretFlow.Connectors.Microsoft365.Graph;

namespace CretFlow.Connectors.Tests.Flows;

// The pure parts of the Microsoft 365 trigger: a Graph event as a CalendarEvent, and the cursor, which keeps a link
// byte for byte and knows the settings it was read under.
public sealed class Microsoft365TriggerPartsTests
{
    private static readonly DateTime Monday = new(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Microsoft365CalendarChangesSettings Defaults = new(7, 120, 2);

    private const string OccurrenceId = "synthetic-occurrence-1";
    private const string SeriesId = "synthetic-series-1";
    private const string SingleId = "synthetic-single-1";

    [Fact]
    public void ToCalendarEvent_EventWithEveryDetail_MapsEachOne()
    {
        // Arrange
        var graphEvent = new GraphEvent
        {
            Id = OccurrenceId,
            Type = GraphEventType.Exception,
            SeriesMasterId = SeriesId,
            ChangeKey = "ck-000001",
            StartUtc = Monday,
            EndUtc = Monday.AddHours(1),
            IsAllDay = false,
            Subject = "Contoso review",
            ShowAs = "tentative",
            Sensitivity = "confidential",
            Response = "notResponded",
            IsOrganizer = false,
            ResponseRequested = true,
            IsCancelled = false,
            Location = "Contoso office",
            OnlineMeetingJoinUrl = "https://meet.contoso.example/review",
            OrganizerName = "Robin Sample",
            AttendeeCount = 3,
            HideAttendees = true,
            BodyContentType = "html",
            BodyContent = "<p>Agenda</p>",
        };

        // Act
        var mapped = GraphEventMapping.ToCalendarEvent(graphEvent);

        // Assert
        Assert.Equal(
            new CalendarEvent
            {
                SourceKey = OccurrenceId,
                SeriesId = SeriesId,
                ChangeKey = "ck-000001",
                Subject = "Contoso review",
                StartUtc = Monday,
                EndUtc = Monday.AddHours(1),
                IsAllDay = false,
                ShowAs = ShowAs.Tentative,
                Sensitivity = Sensitivity.Confidential,
                ResponseStatus = ResponseStatus.NotResponded,
                IsOrganizer = false,
                ResponseRequested = true,
                IsCancelled = false,
                LocationDisplayName = "Contoso office",
                JoinUrl = "https://meet.contoso.example/review",
                OrganizerName = "Robin Sample",
                AttendeeCount = 3,
                HideAttendees = true,
                Body = new EventBody("<p>Agenda</p>", BodyContentType.Html),
            },
            mapped);
        Assert.Equal(DateTimeKind.Utc, mapped.StartUtc.Kind);
    }

    [Fact]
    public void ToCalendarEvent_EventWithoutBodyOrLocationAndAnUnknownSensitivity_HasNoBodyNoLocationAndIsPrivate()
    {
        // Arrange
        var graphEvent = new GraphEvent
        {
            Id = SingleId,
            Type = GraphEventType.SingleInstance,
            StartUtc = Monday,
            EndUtc = Monday.AddHours(1),
            Subject = "Fabrikam lunch",
            ShowAs = "somethingNew",
            Sensitivity = "somethingNew",
            Location = "",
        };

        // Act
        var mapped = GraphEventMapping.ToCalendarEvent(graphEvent);

        // Assert
        Assert.Equal((null, (EventBody?)null, Sensitivity.Private, ShowAs.Unknown, ResponseStatus.None, (string?)null), (mapped.LocationDisplayName, mapped.Body, mapped.Sensitivity, mapped.ShowAs, mapped.ResponseStatus, mapped.SeriesId));
    }

    [Theory]
    [InlineData("https://graph.microsoft.com/v1.0/me/calendarView/delta?$deltatoken=a%2Bb%2Fc%3Dd%7Ee+f")]
    [InlineData("https://graph.microsoft.com/v1.0/me/calendarView/delta?$deltatoken=plain")]
    public void Cursor_WrittenAndReadAgain_KeepsTheLinkByteForByteAndTheWindow(string link)
    {
        // Arrange
        var cursor = new Microsoft365Cursor(link, new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc), new DateTime(2027, 4, 9, 0, 0, 0, DateTimeKind.Utc));

        // Act
        var read = Microsoft365Cursor.Read(cursor.ToJson());

        // Assert
        Assert.Equal(cursor, read);
        Assert.True(GraphLink.TryCreate(read!.DeltaLink, out var graphLink));
        Assert.Equal(link, graphLink.Value);
        Assert.Equal(nameof(Microsoft365Cursor), cursor.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("cursor-1")]
    [InlineData("[]")]
    [InlineData("""{"deltaLink":"https://graph.microsoft.com/x"}""")]
    [InlineData("""{"deltaLink":1,"windowStartUtc":"2026-12-03T00:00:00Z","windowEndUtc":"2027-04-09T00:00:00Z"}""")]
    [InlineData("""{"deltaLink":"https://graph.microsoft.com/x","windowStartUtc":"2027-04-09T00:00:00Z","windowEndUtc":"2026-12-03T00:00:00Z"}""")]
    public void Cursor_NotWrittenByTheTrigger_IsNotRead(string? json)
    {
        // Act
        var read = Microsoft365Cursor.Read(json);

        // Assert
        Assert.Null(read);
    }

    [Theory]
    [InlineData(7, 120, 0, true)]
    [InlineData(7, 120, 3, true)]
    [InlineData(7, 60, 0, false)]
    [InlineData(14, 120, 0, false)]
    [InlineData(8, 119, 0, false)]
    [InlineData(8, 119, 1, true)]
    public void Fits_SettingsAndDaysSinceTheRound_TellWhetherTheStoredWindowIsTheirs(int daysBack, int daysAhead, int daysSinceTheRound, bool fits)
    {
        // Arrange
        var roundDay = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
        var cursor = new Microsoft365Cursor("https://graph.microsoft.com/x", roundDay.AddDays(-Defaults.DaysBack), roundDay.AddDays(Defaults.DaysAhead));

        // Act
        var result = cursor.Fits(Defaults with { DaysBack = daysBack, DaysAhead = daysAhead }, roundDay.AddDays(daysSinceTheRound));

        // Assert
        Assert.Equal(fits, result);
    }
}

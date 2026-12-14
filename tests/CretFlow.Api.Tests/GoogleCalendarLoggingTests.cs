using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Google;
using CretFlow.Connectors.Google.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CretFlow.Api.Tests;

// The Calendar API's requests write no request lines: a primary calendar's id is the owner's address, and it is in the
// path. The events client writes its own line for every answer that is not a success, with CretFlow's event id and
// Google's status and reason only.
public sealed class GoogleCalendarLoggingTests : IDisposable
{
    private const string AccessToken = "synthetic-access-token-1";
    private const string CalendarId = "alex@example.com";
    private const string Title = "Contoso quarterly review with Alex Example";
    private const string EventsCategory = "CretFlow.Connectors.Google.Events.GoogleCalendarEventsClient";
    private const string CalendarsCategory = "CretFlow.Connectors.Google.GoogleCalendarListClient";

    private static readonly Guid FlowId = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly DateTime Monday = new(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);

    private readonly TestDirectory _directory = new();
    private readonly FakeGoogleCalendar _google = new();

    public GoogleCalendarLoggingTests() => _google.Add(CalendarId, "Alex Example", "owner", primary: true);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task FailedCall_GooglesAnswer_IsLoggedWithTheOperationEventIdStatusAndReason()
    {
        // Arrange
        using var application = Application();
        var client = application.Services.GetRequiredService<IGoogleCalendarEventsClient>();
        var body = Body("synthetic-event-1");
        var inserted = Assert.IsType<GoogleEventAnswer.Written>(await client.InsertAsync(AccessToken, CalendarId, body, Token)).Event;
        _google.FailNext(GoogleFault.UserRateLimitExceeded);

        // Act
        var answer = await client.UpdateAsync(AccessToken, CalendarId, body.Id, body, inserted.ETag!, Token);

        // Assert
        Assert.IsType<GoogleEventAnswer.RateLimited>(answer);
        var line = Assert.Single(application.Logs.Entries, entry => entry.Category == EventsCategory);
        Assert.Equal(LogLevel.Warning, line.Level);
        Assert.Equal($"Google Calendar events update of event {body.Id} was not carried out: status 403, reason userRateLimitExceeded, answer RateLimited", line.Message);
    }

    [Fact]
    public async Task EveryCall_CalendarIdIsAnAddress_NoLogLineHoldsIt()
    {
        // Arrange
        using var application = Application();
        var events = application.Services.GetRequiredService<IGoogleCalendarEventsClient>();
        var calendars = application.Services.GetRequiredService<IGoogleCalendarListClient>();
        var body = Body("synthetic-event-1");

        // Act
        var inserted = Assert.IsType<GoogleEventAnswer.Written>(await events.InsertAsync(AccessToken, CalendarId, body, Token)).Event;
        await events.GetAsync(AccessToken, CalendarId, body.Id, Token);
        await events.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(FlowId), Monday, Monday.AddDays(1), null, Token);
        await events.UpdateAsync(AccessToken, CalendarId, body.Id, body, inserted.ETag!, Token);
        await events.InsertAsync(AccessToken, CalendarId, body, Token);
        await events.DeleteAsync(AccessToken, CalendarId, body.Id, Token);
        await events.DeleteAsync(AccessToken, CalendarId, body.Id, Token);
        _google.FailNext(GoogleFault.QuotaExceeded);
        await events.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(FlowId), Monday, Monday.AddDays(1), null, Token);
        await calendars.GetCalendarAsync(AccessToken, CalendarId, CalendarAccess.Created, Token);
        _google.FailNext(GoogleFault.Unavailable, times: 5);
        await calendars.GetCalendarAsync(AccessToken, CalendarId, CalendarAccess.Created, Token);

        // Assert
        var entries = application.Logs.Entries;
        Assert.All(entries, entry =>
        {
            Assert.DoesNotContain("alex@example.com", entry.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("alex%40example.com", entry.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(AccessToken, entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(Title, entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("calendar/v3", entry.Message, StringComparison.Ordinal);
        });
        Assert.Equal(3, entries.Count(entry => entry.Category == EventsCategory));
    }

    // S-039: the calendar list client's failures have a line of their own, as the events client's do, without the
    // calendar id, the query or a token.
    [Fact]
    public async Task FailedCalendarListCall_GooglesAnswer_OneWarningLineWithTheOperationStatusAndReasonOnly()
    {
        // Arrange
        using var application = Application();
        var calendars = application.Services.GetRequiredService<IGoogleCalendarListClient>();
        const string Refusal = """{"error":{"code":403,"message":"The owner alex@example.com may not read this.","errors":[{"reason":"insufficientPermissions"}]}}""";

        // Act
        _google.AnswerNext(System.Net.HttpStatusCode.Forbidden, Refusal);
        var get = await calendars.GetCalendarAsync(AccessToken, CalendarId, CalendarAccess.Owned, Token);
        _google.AnswerNext(System.Net.HttpStatusCode.Forbidden, Refusal);
        var list = await calendars.ListOwnedCalendarsAsync(AccessToken, Token);
        await calendars.GetCalendarAsync(AccessToken, CalendarId, CalendarAccess.Owned, Token);
        await calendars.GetCalendarAsync(AccessToken, "gone@example.com", CalendarAccess.Created, Token);

        // Assert
        Assert.IsType<GoogleCalendarAnswer.Refused>(get);
        Assert.IsType<GoogleCalendarAnswer.Refused>(list);
        var lines = application.Logs.Entries.Where(entry => entry.Category == CalendarsCategory).ToList();
        Assert.Equal(
            [
                "Google Calendar calendars get was not carried out: status 403, reason insufficientPermissions, answer Refused",
                "Google Calendar calendars list was not carried out: status 403, reason insufficientPermissions, answer Refused",
            ],
            lines.Select(line => line.Message));
        Assert.All(lines, line => Assert.Equal(LogLevel.Warning, line.Level));
        Assert.All(application.Logs.Entries, entry =>
        {
            Assert.DoesNotContain("example.com", entry.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("minAccessRole", entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(AccessToken, entry.Message, StringComparison.Ordinal);
        });
    }

    private CretFlowApplication Application() => new CretFlowApplication(_directory).WithGoogleCalendar(_google);

    private static GoogleEventBody Body(string source) => new()
    {
        Id = MirrorEventId.For(FlowId, source, 0),
        Title = Title,
        Start = GoogleEventTime.At(Monday.AddHours(9)),
        End = GoogleEventTime.At(Monday.AddHours(10)),
        Tags = MirrorTags.ForMirror(FlowId, source),
    };
}

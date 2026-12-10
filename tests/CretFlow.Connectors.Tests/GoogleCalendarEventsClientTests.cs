using System.Net;
using System.Text;
using System.Text.Json;
using CretFlow.Connectors.Google;
using CretFlow.Connectors.Google.Events;
using Microsoft.Extensions.Logging.Abstractions;

namespace CretFlow.Connectors.Tests;

// The events client against answers written by hand: the requests it sends (REQ-035, REQ-041), the answer it makes of
// every HTTP answer (REQ-045), and that reading an answer, however malformed, never throws and never carries what
// Google sent.
public sealed class GoogleCalendarEventsClientTests
{
    private const string AccessToken = "synthetic-access-token-1";
    private const string Marker = "synthetic-unreadable-value";
    private const string CalendarId = "alex@example.com";
    private const string ETag = "\"0000000000000007\"";

    private static readonly Guid FlowId = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly string EventId = MirrorEventId.For(FlowId, "synthetic-event-1", 0);

    private readonly List<RecordedRequest> _requests = [];

    public enum ClientCall
    {
        Insert,
        Get,
        Update,
        Delete,
        List,
    }

    [Fact]
    public async Task Insert_Body_PostsTheWholeEventWithItsOwnIdAndSendUpdatesNone()
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.OK, EventJson(EventId, ETag)));

        // Act
        var answer = await client.InsertAsync(AccessToken, CalendarId, Body(), TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<GoogleEventAnswer.Written>(answer);
        var request = Assert.Single(_requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://www.googleapis.com/calendar/v3/calendars/alex%40example.com/events?sendUpdates=none", request.Uri);
        Assert.Equal($"Bearer {AccessToken}", request.Authorization);
        Assert.Null(request.IfMatch);
        using var body = JsonDocument.Parse(request.Body!);
        var root = body.RootElement;
        Assert.Equal(
            ["id", "summary", "start", "end", "transparency", "visibility", "location", "description", "source", "reminders", "extendedProperties", "eventType", "status"],
            root.EnumerateObject().Select(member => member.Name));
        Assert.Equal(EventId, root.GetProperty("id").GetString());
        Assert.Equal("Contoso review", root.GetProperty("summary").GetString());
        Assert.Equal("2026-12-14T09:00:00Z", root.GetProperty("start").GetProperty("dateTime").GetString());
        Assert.Equal("2026-12-14T10:30:00Z", root.GetProperty("end").GetProperty("dateTime").GetString());
        Assert.Equal("transparent", root.GetProperty("transparency").GetString());
        Assert.Equal("private", root.GetProperty("visibility").GetString());
        Assert.Equal("Fabrikam, room 2", root.GetProperty("location").GetString());
        Assert.Equal("Organizer: Robin Sample", root.GetProperty("description").GetString());
        Assert.Equal("https://outlook.office365.com/calendar/item/synthetic-event-1", root.GetProperty("source").GetProperty("url").GetString());
        Assert.False(root.GetProperty("reminders").GetProperty("useDefault").GetBoolean());
        Assert.Equal(0, root.GetProperty("reminders").GetProperty("overrides").GetArrayLength());
        Assert.Equal("00000000-0000-0000-0000-000000000001", root.GetProperty("extendedProperties").GetProperty("private").GetProperty("cf.flow").GetString());
        Assert.Equal(MirrorTags.SourceHash("synthetic-event-1"), root.GetProperty("extendedProperties").GetProperty("private").GetProperty("cf.src").GetString());
        Assert.Equal("default", root.GetProperty("eventType").GetString());
        Assert.Equal("confirmed", root.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Insert_AllDayEventWithCalendarReminders_WritesDatesAndUseDefault()
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.OK, EventJson(EventId, ETag)));
        var allDay = Body() with
        {
            Start = GoogleEventTime.OnDate(new DateOnly(2026, 12, 14)),
            End = GoogleEventTime.OnDate(new DateOnly(2026, 12, 17)),
            Reminders = GoogleEventReminders.CalendarDefault,
            Transparency = GoogleTransparency.Opaque,
            Visibility = GoogleVisibility.Default,
            Location = null,
            Description = null,
            SourceUrl = null,
        };

        // Act
        await client.InsertAsync(AccessToken, CalendarId, allDay, TestContext.Current.CancellationToken);

        // Assert
        using var body = JsonDocument.Parse(Assert.Single(_requests).Body!);
        var root = body.RootElement;
        Assert.Equal("""{"date":"2026-12-14"}""", root.GetProperty("start").GetRawText());
        Assert.Equal("""{"date":"2026-12-17"}""", root.GetProperty("end").GetRawText());
        Assert.Equal("""{"useDefault":true}""", root.GetProperty("reminders").GetRawText());
        Assert.Equal("opaque", root.GetProperty("transparency").GetString());
        Assert.Equal("default", root.GetProperty("visibility").GetString());
        Assert.False(root.TryGetProperty("location", out _));
        Assert.False(root.TryGetProperty("description", out _));
        Assert.False(root.TryGetProperty("source", out _));
    }

    [Fact]
    public async Task Insert_Answer_IsWrittenWithTheEtagStatusTimesAndTags()
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.OK, $$$"""
            {"kind":"calendar#event","id":"{{{EventId}}}","etag":"\"0000000000000007\"","status":"confirmed","updated":"2026-12-10T08:15:00.000Z",
             "summary":"{{{Marker}}}","start":{"dateTime":"2026-12-14T10:00:00+01:00","timeZone":"Europe/Berlin"},"end":{"dateTime":"2026-12-14T11:30:00+01:00"},
             "extendedProperties":{"private":{"cf.flow":"00000000-0000-0000-0000-000000000001","cf.src":"abc","other":7} } }
            """));

        // Act
        var answer = await client.InsertAsync(AccessToken, CalendarId, Body(), TestContext.Current.CancellationToken);

        // Assert
        var written = Assert.IsType<GoogleEventAnswer.Written>(answer).Event;
        Assert.Equal(EventId, written.Id);
        Assert.Equal(ETag, written.ETag);
        Assert.Equal(GoogleEventStatus.Confirmed, written.Status);
        Assert.Equal(new DateTime(2026, 12, 10, 8, 15, 0, DateTimeKind.Utc), written.UpdatedUtc);
        Assert.Equal(GoogleEventTime.At(new DateTime(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc)), written.Start);
        Assert.Equal(GoogleEventTime.At(new DateTime(2026, 12, 14, 10, 30, 0, DateTimeKind.Utc)), written.End);
        Assert.Equal(new Dictionary<string, string> { ["cf.flow"] = "00000000-0000-0000-0000-000000000001", ["cf.src"] = "abc" }, written.Tags);
        Assert.DoesNotContain(Marker, answer.ToString(), StringComparison.Ordinal);
    }

    // A time without an offset is read as UTC, whatever the machine's time zone.
    [Fact]
    public async Task Get_TimesWithoutAnOffset_AreReadAsUtc()
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.OK, $$$"""
            {"id":"{{{EventId}}}","etag":"\"0000000000000007\"","updated":"2026-12-10T08:15:00.000","start":{"dateTime":"2026-12-14T09:00:00"},"end":{"dateTime":"2026-12-14T10:30:00"}}
            """));

        // Act
        var answer = await client.GetAsync(AccessToken, CalendarId, EventId, TestContext.Current.CancellationToken);

        // Assert
        var found = Assert.IsType<GoogleEventAnswer.Found>(answer).Event;
        Assert.Equal(new DateTime(2026, 12, 10, 8, 15, 0, DateTimeKind.Utc), found.UpdatedUtc);
        Assert.Equal(GoogleEventTime.At(new DateTime(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc)), found.Start);
        Assert.Equal(GoogleEventTime.At(new DateTime(2026, 12, 14, 10, 30, 0, DateTimeKind.Utc)), found.End);
    }

    [Fact]
    public async Task Update_BodyAndEtag_PutsTheWholeEventWithIfMatchAndSendUpdatesNone()
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.OK, EventJson(EventId, "\"0000000000000008\"")));

        // Act
        var answer = await client.UpdateAsync(AccessToken, CalendarId, EventId, Body(), ETag, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("\"0000000000000008\"", Assert.IsType<GoogleEventAnswer.Written>(answer).Event.ETag);
        var request = Assert.Single(_requests);
        Assert.Equal(HttpMethod.Put, request.Method);
        Assert.Equal($"https://www.googleapis.com/calendar/v3/calendars/alex%40example.com/events/{EventId}?sendUpdates=none", request.Uri);
        Assert.Equal(ETag, request.IfMatch);
        using var body = JsonDocument.Parse(request.Body!);
        Assert.False(body.RootElement.TryGetProperty("id", out _));
        Assert.Equal("Contoso review", body.RootElement.GetProperty("summary").GetString());
        Assert.Equal("default", body.RootElement.GetProperty("eventType").GetString());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Update_WithoutAnEtag_IsRefusedBeforeAnythingIsSent(string etag)
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.OK, EventJson(EventId, ETag)));

        // Act
        var refusal = await Record.ExceptionAsync(() => client.UpdateAsync(AccessToken, CalendarId, EventId, Body(), etag, TestContext.Current.CancellationToken));

        // Assert
        Assert.IsType<ArgumentException>(refusal);
        Assert.Empty(_requests);
    }

    [Fact]
    public async Task Delete_Event_DeletesWithSendUpdatesNoneAndIsDeletedOnA204()
    {
        // Arrange
        var client = Client(new HttpResponseMessage(HttpStatusCode.NoContent));

        // Act
        var answer = await client.DeleteAsync(AccessToken, CalendarId, EventId, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<GoogleEventAnswer.Deleted>(answer);
        var request = Assert.Single(_requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal($"https://www.googleapis.com/calendar/v3/calendars/alex%40example.com/events/{EventId}?sendUpdates=none", request.Uri);
        Assert.Null(request.Body);
    }

    [Fact]
    public async Task Get_CancelledEvent_IsFoundCancelled()
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.OK, $$$"""{"id":"{{{EventId}}}","etag":"\"0000000000000009\"","status":"cancelled"}"""));

        // Act
        var answer = await client.GetAsync(AccessToken, CalendarId, EventId, TestContext.Current.CancellationToken);

        // Assert
        var found = Assert.IsType<GoogleEventAnswer.Found>(answer).Event;
        Assert.True(found.IsCancelled);
        Assert.Null(found.Start);
        Assert.Empty(found.Tags);
        var request = Assert.Single(_requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"https://www.googleapis.com/calendar/v3/calendars/alex%40example.com/events/{EventId}", request.Uri);
    }

    [Fact]
    public async Task ListTagged_PageToken_AsksForOnePropertyCancelledEventsAndTheTimeBounds()
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.OK, $$$"""
            {"kind":"calendar#events","items":[{{{EventJson(EventId, ETag)}}},{"id":"abcdefgh","etag":"\"0000000000000010\"","status":"cancelled","start":{"date":"2026-12-15"},"end":{"date":"2026-12-16"}}],
             "nextPageToken":"page/2+"}
            """));

        // Act
        var answer = await client.ListTaggedAsync(
            AccessToken,
            CalendarId,
            MirrorTags.FlowFilter(FlowId),
            new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2027, 4, 9, 0, 0, 0, DateTimeKind.Utc),
            "page/1+",
            TestContext.Current.CancellationToken);

        // Assert
        var page = Assert.IsType<GoogleEventPage>(answer);
        Assert.Equal([EventId, "abcdefgh"], page.Events.Select(listed => listed.Id));
        Assert.True(page.Events[1].IsCancelled);
        Assert.Equal(GoogleEventTime.OnDate(new DateOnly(2026, 12, 15)), page.Events[1].Start);
        Assert.Equal("page/2+", page.NextPageToken);
        var request = Assert.Single(_requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(
            "https://www.googleapis.com/calendar/v3/calendars/alex%40example.com/events?privateExtendedProperty=cf.flow%3D00000000-0000-0000-0000-000000000001"
                + "&showDeleted=true&singleEvents=true&timeMin=2026-12-03T00%3A00%3A00Z&timeMax=2027-04-09T00%3A00%3A00Z&maxResults=250&pageToken=page%2F1%2B",
            request.Uri);
    }

    // Google guarantees only the id of a deleted event that a list with showDeleted returns.
    [Fact]
    public async Task ListTagged_CancelledEventWithOnlyItsId_IsReadWithoutTheRest()
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.OK, $$$"""{"items":[{{{EventJson(EventId, ETag)}}},{"id":"abcdefgh","status":"cancelled"}]}"""));

        // Act
        var answer = await client.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(FlowId), DateTime.UnixEpoch, DateTime.UnixEpoch.AddDays(1), null, TestContext.Current.CancellationToken);

        // Assert
        var page = Assert.IsType<GoogleEventPage>(answer);
        Assert.Equal(ETag, page.Events[0].ETag);
        Assert.Equal(new GoogleEvent("abcdefgh", ETag: null, GoogleEventStatus.Cancelled, UpdatedUtc: null, Start: null, End: null, page.Events[1].Tags), page.Events[1]);
        Assert.Empty(page.Events[1].Tags);
    }

    [Theory]
    [InlineData("""{"id":"abcdefgh"}""")]
    [InlineData("""{"id":"abcdefgh","status":"confirmed"}""")]
    [InlineData("""{"id":"abcdefgh","status":"tentative","etag":""}""")]
    public async Task Get_EventThatIsNotCancelledWithoutAnEtag_IsUnreadable(string body)
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.OK, body));

        // Act
        var answer = await client.GetAsync(AccessToken, CalendarId, EventId, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<GoogleEventAnswer.Unavailable>(answer);
    }

    // Google's bounds are written in whole seconds; the window never becomes narrower than the one asked for.
    [Fact]
    public async Task ListTagged_BoundsWithAFractionOfASecond_RoundOutwards()
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.OK, "{}"));
        var timeMin = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(999);
        var timeMax = new DateTime(2027, 4, 9, 0, 0, 0, DateTimeKind.Utc).AddTicks(1);

        // Act
        await client.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(FlowId), timeMin, timeMax, null, TestContext.Current.CancellationToken);

        // Assert
        var query = new Uri(Assert.Single(_requests).Uri).Query;
        Assert.Contains("&timeMin=2026-12-03T00%3A00%3A00Z&", query, StringComparison.Ordinal);
        Assert.Contains("&timeMax=2027-04-09T00%3A00%3A01Z&", query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ListTagged_LastEmptyPage_HasNoEventsAndNoToken()
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.OK, """{"kind":"calendar#events"}"""));

        // Act
        var answer = await client.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(FlowId), DateTime.UnixEpoch, DateTime.UnixEpoch.AddDays(1), null, TestContext.Current.CancellationToken);

        // Assert
        var page = Assert.IsType<GoogleEventPage>(answer);
        Assert.Empty(page.Events);
        Assert.Null(page.NextPageToken);
        Assert.DoesNotContain("pageToken", Assert.Single(_requests).Uri, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("cf.flow")]
    [InlineData("=00000000-0000-0000-0000-000000000001")]
    public async Task ListTagged_PropertyWithoutKeyAndValue_IsRefusedBeforeAnythingIsSent(string property)
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.OK, "{}"));

        // Act
        var refusal = await Record.ExceptionAsync(() => client.ListTaggedAsync(AccessToken, CalendarId, property, DateTime.UnixEpoch, DateTime.UnixEpoch.AddDays(1), null, TestContext.Current.CancellationToken));

        // Assert
        Assert.IsType<ArgumentException>(refusal);
        Assert.Empty(_requests);
    }

    [Fact]
    public async Task ListTagged_LocalTime_IsRefusedBeforeAnythingIsSent()
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.OK, "{}"));
        var local = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Local);

        // Act
        var refusal = await Record.ExceptionAsync(() => client.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(FlowId), local, local.AddDays(1), null, TestContext.Current.CancellationToken));

        // Assert
        Assert.IsType<ArgumentException>(refusal);
        Assert.Empty(_requests);
    }

    [Fact]
    public async Task Insert_BodyMixingATimeAndADate_IsRefusedBeforeAnythingIsSent()
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.OK, "{}"));
        var mixed = Body() with { End = GoogleEventTime.OnDate(new DateOnly(2026, 12, 15)) };

        // Act
        var refusal = await Record.ExceptionAsync(() => client.InsertAsync(AccessToken, CalendarId, mixed, TestContext.Current.CancellationToken));

        // Assert
        Assert.IsType<ArgumentException>(refusal);
        Assert.Empty(_requests);
    }

    // REQ-035, first scenario, and REQ-041, second scenario: this test fails when a write lacks sendUpdates=none or
    // carries attendees, or when an update lacks If-Match.
    [Fact]
    public async Task EveryWrite_AnyEvent_CarriesSendUpdatesNoneNoAttendeesAndForAnUpdateIfMatch()
    {
        // Arrange
        var client = new GoogleCalendarEventsClient(
            new HttpClient(new Stub(_requests, request => request.Method == HttpMethod.Delete ? new HttpResponseMessage(HttpStatusCode.NoContent) : Json(HttpStatusCode.OK, EventJson(EventId, ETag))))
            {
                BaseAddress = GoogleCalendarApi.BaseAddress,
            },
            TimeProvider.System, NullLogger<GoogleCalendarEventsClient>.Instance);

        // Act
        await client.InsertAsync(AccessToken, CalendarId, Body(), TestContext.Current.CancellationToken);
        await client.UpdateAsync(AccessToken, CalendarId, EventId, Body(), ETag, TestContext.Current.CancellationToken);
        await client.DeleteAsync(AccessToken, CalendarId, EventId, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal([HttpMethod.Post, HttpMethod.Put, HttpMethod.Delete], _requests.Select(request => request.Method));
        Assert.All(_requests, request =>
        {
            Assert.Equal("?sendUpdates=none", new Uri(request.Uri).Query);
            Assert.DoesNotContain("attendee", request.Body ?? "", StringComparison.OrdinalIgnoreCase);
        });
        Assert.Equal(ETag, _requests.Single(request => request.Method == HttpMethod.Put).IfMatch);
        Assert.All(_requests, request => Assert.True(request.Repeatable));
    }

    [Fact]
    public void GoogleEventBody_Members_HaveNoPlaceForAttendees()
    {
        // Act
        var members = typeof(GoogleEventBody).GetMembers().Select(member => member.Name);

        // Assert
        Assert.DoesNotContain(members, name => name.Contains("attendee", StringComparison.OrdinalIgnoreCase) || name.Contains("guest", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void GoogleEventBody_Text_ShowsTheIdButNoCalendarContent()
    {
        // Act
        var text = (Body() with { Title = Marker, Location = Marker, Description = Marker }).ToString();

        // Assert
        Assert.Contains(EventId, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Marker, text, StringComparison.Ordinal);
    }

    public static TheoryData<ClientCall, HttpStatusCode, string, Type> Answers => new()
    {
        { ClientCall.Insert, HttpStatusCode.Conflict, Error(409, "duplicate"), typeof(GoogleEventAnswer.AlreadyExists) },
        { ClientCall.Update, HttpStatusCode.Conflict, Error(409, "duplicate"), typeof(GoogleEventAnswer.Refused) },
        { ClientCall.Update, HttpStatusCode.PreconditionFailed, Error(412, "conditionNotMet"), typeof(GoogleEventAnswer.PreconditionFailed) },
        { ClientCall.Get, HttpStatusCode.NotFound, Error(404, "notFound"), typeof(GoogleEventAnswer.NotFound) },
        { ClientCall.Update, HttpStatusCode.NotFound, Error(404, "notFound"), typeof(GoogleEventAnswer.NotFound) },
        { ClientCall.Delete, HttpStatusCode.NotFound, Error(404, "notFound"), typeof(GoogleEventAnswer.NotFound) },
        { ClientCall.List, HttpStatusCode.NotFound, Error(404, "notFound"), typeof(GoogleEventAnswer.NotFound) },
        { ClientCall.Delete, HttpStatusCode.Gone, Error(410, "deleted"), typeof(GoogleEventAnswer.Gone) },
        { ClientCall.Insert, HttpStatusCode.TooManyRequests, Error(429, "rateLimitExceeded"), typeof(GoogleEventAnswer.RateLimited) },
        { ClientCall.List, HttpStatusCode.TooManyRequests, "", typeof(GoogleEventAnswer.RateLimited) },
        { ClientCall.Update, HttpStatusCode.Forbidden, Error(403, "rateLimitExceeded"), typeof(GoogleEventAnswer.RateLimited) },
        { ClientCall.Insert, HttpStatusCode.Forbidden, Error(403, "userRateLimitExceeded"), typeof(GoogleEventAnswer.RateLimited) },
        { ClientCall.Get, HttpStatusCode.Forbidden, Error(403, "userRateLimitExceeded"), typeof(GoogleEventAnswer.RateLimited) },
        { ClientCall.Delete, HttpStatusCode.Forbidden, Error(403, "quotaExceeded"), typeof(GoogleEventAnswer.QuotaExceeded) },
        { ClientCall.Insert, HttpStatusCode.Forbidden, Error(403, "quotaExceeded"), typeof(GoogleEventAnswer.QuotaExceeded) },
        { ClientCall.Insert, HttpStatusCode.Forbidden, Error(403, "forbidden"), typeof(GoogleEventAnswer.Refused) },
        { ClientCall.Get, HttpStatusCode.Forbidden, "<html>synthetic-unreadable-value</html>", typeof(GoogleEventAnswer.Refused) },
        { ClientCall.Insert, HttpStatusCode.Unauthorized, Error(401, "authError"), typeof(GoogleEventAnswer.Unauthorized) },
        { ClientCall.List, HttpStatusCode.Unauthorized, "", typeof(GoogleEventAnswer.Unauthorized) },
        { ClientCall.Insert, HttpStatusCode.BadRequest, Error(400, "invalid"), typeof(GoogleEventAnswer.Refused) },
        { ClientCall.Update, HttpStatusCode.RequestTimeout, "", typeof(GoogleEventAnswer.Unavailable) },
        { ClientCall.Insert, HttpStatusCode.ServiceUnavailable, Error(503, "backendError"), typeof(GoogleEventAnswer.Unavailable) },
        { ClientCall.Delete, HttpStatusCode.InternalServerError, "<html>synthetic-unreadable-value</html>", typeof(GoogleEventAnswer.Unavailable) },
        { ClientCall.Insert, HttpStatusCode.OK, "", typeof(GoogleEventAnswer.Unavailable) },
        { ClientCall.Get, HttpStatusCode.OK, "synthetic-unreadable-value", typeof(GoogleEventAnswer.Unavailable) },
        { ClientCall.Update, HttpStatusCode.OK, """["synthetic-unreadable-value"]""", typeof(GoogleEventAnswer.Unavailable) },
        { ClientCall.Get, HttpStatusCode.OK, """{"id":"synthetic-unreadable-value","status":"confirmed"}""", typeof(GoogleEventAnswer.Unavailable) },
        { ClientCall.Insert, HttpStatusCode.OK, """{"id":7,"etag":"\"1\""}""", typeof(GoogleEventAnswer.Unavailable) },
        { ClientCall.Get, HttpStatusCode.OK, """{"id":"abcdefgh","etag":"\"1\"","start":{"dateTime":"synthetic-unreadable-value"}}""", typeof(GoogleEventAnswer.Unavailable) },
        { ClientCall.Get, HttpStatusCode.OK, """{"id":"abcdefgh","etag":"\"1\"","end":{"date":"14-12-2026"}}""", typeof(GoogleEventAnswer.Unavailable) },
        { ClientCall.Get, HttpStatusCode.OK, """{"id":"abcdefgh","etag":"\"1\"","start":"synthetic-unreadable-value"}""", typeof(GoogleEventAnswer.Unavailable) },
        { ClientCall.List, HttpStatusCode.OK, """{"items":"synthetic-unreadable-value"}""", typeof(GoogleEventAnswer.Unavailable) },
        { ClientCall.List, HttpStatusCode.OK, """{"items":[{"id":"abcdefgh","status":"cancelled","etag":7}]}""", typeof(GoogleEventAnswer.Unavailable) },
        { ClientCall.List, HttpStatusCode.OK, """{"items":[{"id":"abcdefgh","status":"cancelled","start":"synthetic-unreadable-value"}]}""", typeof(GoogleEventAnswer.Unavailable) },
        { ClientCall.List, HttpStatusCode.OK, """{"items":[{"id":"abcdefgh","etag":"\"1\""},{"id":"synthetic-unreadable-value"}]}""", typeof(GoogleEventAnswer.Unavailable) },
        { ClientCall.List, HttpStatusCode.OK, """{"items":[42]}""", typeof(GoogleEventAnswer.Unavailable) },
        { ClientCall.List, HttpStatusCode.OK, """{"items":[], "nextPageToken": }""", typeof(GoogleEventAnswer.Unavailable) },
        { ClientCall.Delete, HttpStatusCode.OK, "synthetic-unreadable-value", typeof(GoogleEventAnswer.Deleted) },
        { ClientCall.Get, HttpStatusCode.OK, """{"id":"abcdefgh","etag":"\"1\"","status":["synthetic-unreadable-value"],"updated":"synthetic-unreadable-value","extendedProperties":{"private":[1]}}""", typeof(GoogleEventAnswer.Found) },
    };

    // REQ-045, second and third scenarios, the client half: every answer class from its HTTP answer.
    [Theory]
    [MemberData(nameof(Answers))]
    public async Task EveryCall_HttpAnswer_IsItsTypedAnswerAndNeverThrows(ClientCall call, HttpStatusCode statusCode, string body, Type expected)
    {
        // Arrange
        var client = Client(Json(statusCode, body));

        // Act
        var answer = await SendAsync(client, call);

        // Assert
        Assert.IsType(expected, answer);
        Assert.DoesNotContain(Marker, answer.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(AccessToken, answer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refused_GooglesReason_IsKeptWhenPlain()
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.Forbidden, Error(403, "forbiddenForNonOrganizer")), Json(HttpStatusCode.BadRequest, """{"error":{"errors":[{"reason":"synthetic-unreadable-value with spaces"}]}}"""));

        // Act
        var plain = await client.InsertAsync(AccessToken, CalendarId, Body(), TestContext.Current.CancellationToken);
        var unreadable = await client.InsertAsync(AccessToken, CalendarId, Body(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new GoogleEventAnswer.Refused(403, "forbiddenForNonOrganizer"), plain);
        Assert.Equal(new GoogleEventAnswer.Refused(400, null), unreadable);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "")]
    [InlineData(HttpStatusCode.Forbidden, """{"error":{"code":403,"errors":[{"reason":"userRateLimitExceeded"}]}}""")]
    public async Task RateLimited_RetryAfter_IsTheWaitGoogleAskedFor(HttpStatusCode statusCode, string body)
    {
        // Arrange
        var withWait = Json(statusCode, body);
        withWait.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
        var inThePast = Json(statusCode, body);
        inThePast.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(DateTimeOffset.UnixEpoch);
        var client = Client(withWait, inThePast, Json(statusCode, body));

        // Act
        var answers = new[]
        {
            await client.UpdateAsync(AccessToken, CalendarId, EventId, Body(), ETag, TestContext.Current.CancellationToken),
            await client.UpdateAsync(AccessToken, CalendarId, EventId, Body(), ETag, TestContext.Current.CancellationToken),
            await client.UpdateAsync(AccessToken, CalendarId, EventId, Body(), ETag, TestContext.Current.CancellationToken),
        };

        // Assert
        Assert.Equal(
            [TimeSpan.FromSeconds(30), TimeSpan.Zero, null],
            answers.Select(answer => Assert.IsType<GoogleEventAnswer.RateLimited>(answer).RetryAfter));
    }

    // A redirect is never followed into a success, nor does it throw: the request did not reach the event.
    [Theory]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.NotModified)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task EveryCall_Redirect_IsUnavailable(HttpStatusCode statusCode)
    {
        // Arrange
        var client = new GoogleCalendarEventsClient(
            new HttpClient(new Stub(_requests, _ =>
            {
                var redirect = Json(statusCode, EventJson(EventId, ETag));
                redirect.Headers.Location = new Uri("https://calendar.example/elsewhere");
                return redirect;
            }))
            {
                BaseAddress = GoogleCalendarApi.BaseAddress,
            },
            TimeProvider.System, NullLogger<GoogleCalendarEventsClient>.Instance);

        // Act
        var answers = new List<GoogleEventAnswer>();
        foreach (var call in Enum.GetValues<ClientCall>())
        {
            answers.Add(await SendAsync(client, call));
        }

        // Assert
        Assert.All(answers, answer => Assert.Equal(new GoogleEventAnswer.Unavailable($"HTTP {(int)statusCode}"), answer));
    }

    [Fact]
    public async Task EveryCall_ConnectionFailureOrTimeout_IsUnavailableWithoutTheExceptionsMessage()
    {
        // Arrange
        var failures = new Queue<Exception>([new HttpRequestException(Marker), new TaskCanceledException(Marker), new InvalidOperationException(Marker), new TimeoutException(Marker), new HttpRequestException(Marker)]);
        var client = new GoogleCalendarEventsClient(new HttpClient(new Stub(_requests, _ => throw failures.Dequeue())) { BaseAddress = GoogleCalendarApi.BaseAddress }, TimeProvider.System, NullLogger<GoogleCalendarEventsClient>.Instance);

        // Act
        var answers = new List<GoogleEventAnswer>();
        foreach (var call in Enum.GetValues<ClientCall>())
        {
            answers.Add(await SendAsync(client, call));
        }

        // Assert
        Assert.All(answers, answer => Assert.DoesNotContain(Marker, Assert.IsType<GoogleEventAnswer.Unavailable>(answer).Cause, StringComparison.Ordinal));
    }

    [Fact]
    public async Task EveryCall_CancelledByTheCaller_IsCancelled()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        var client = new GoogleCalendarEventsClient(
            new HttpClient(new Stub(_requests, _ =>
            {
                cancellation.Cancel();
                throw new OperationCanceledException(cancellation.Token);
            }))
            {
                BaseAddress = GoogleCalendarApi.BaseAddress,
            },
            TimeProvider.System, NullLogger<GoogleCalendarEventsClient>.Instance);

        // Act
        var cancelled = await Record.ExceptionAsync(() => client.GetAsync(AccessToken, CalendarId, EventId, cancellation.Token));

        // Assert
        Assert.IsAssignableFrom<OperationCanceledException>(cancelled);
    }

    private static Task<GoogleEventAnswer> SendAsync(GoogleCalendarEventsClient client, ClientCall call)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        return call switch
        {
            ClientCall.Insert => client.InsertAsync(AccessToken, CalendarId, Body(), cancellationToken),
            ClientCall.Get => client.GetAsync(AccessToken, CalendarId, EventId, cancellationToken),
            ClientCall.Update => client.UpdateAsync(AccessToken, CalendarId, EventId, Body(), ETag, cancellationToken),
            ClientCall.Delete => client.DeleteAsync(AccessToken, CalendarId, EventId, cancellationToken),
            ClientCall.List => client.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(FlowId), DateTime.UnixEpoch, DateTime.UnixEpoch.AddDays(1), null, cancellationToken),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }

    private static GoogleEventBody Body() => new()
    {
        Id = EventId,
        Title = "Contoso review",
        Start = GoogleEventTime.At(new DateTime(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc)),
        End = GoogleEventTime.At(new DateTime(2026, 12, 14, 10, 30, 0, DateTimeKind.Utc)),
        Transparency = GoogleTransparency.Transparent,
        Visibility = GoogleVisibility.Private,
        Location = "Fabrikam, room 2",
        Description = "Organizer: Robin Sample",
        SourceUrl = new Uri("https://outlook.office365.com/calendar/item/synthetic-event-1"),
        Tags = MirrorTags.ForMirror(FlowId, "synthetic-event-1"),
    };

    private static string EventJson(string id, string etag) =>
        $$$"""{"kind":"calendar#event","id":"{{{id}}}","etag":{{{JsonSerializer.Serialize(etag)}}},"status":"confirmed","start":{"dateTime":"2026-12-14T09:00:00Z"},"end":{"dateTime":"2026-12-14T10:30:00Z"}}""";

    private static string Error(int code, string reason) => $$$"""{"error":{"code":{{{code}}},"message":"{{{Marker}}}","errors":[{"domain":"global","reason":"{{{reason}}}","message":"{{{Marker}}}"}]}}""";

    private GoogleCalendarEventsClient Client(params HttpResponseMessage[] responses)
    {
        var queue = new Queue<HttpResponseMessage>(responses);
        return new GoogleCalendarEventsClient(new HttpClient(new Stub(_requests, _ => queue.Dequeue())) { BaseAddress = GoogleCalendarApi.BaseAddress }, TimeProvider.System, NullLogger<GoogleCalendarEventsClient>.Instance);
    }

    private static HttpResponseMessage Json(HttpStatusCode statusCode, string body) =>
        new(statusCode) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed record RecordedRequest(HttpMethod Method, string Uri, string? Authorization, string? IfMatch, string? Body, bool Repeatable);

    private sealed class Stub(List<RecordedRequest> requests, Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        private readonly List<RecordedRequest> _recorded = requests;
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _answer = answer;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            var ifMatch = request.Headers.TryGetValues("If-Match", out var values) ? string.Join(",", values) : null;
            var repeatable = request.Options.TryGetValue(GoogleCalendarEventsClient.Repeatable, out var value) && value;
            _recorded.Add(new RecordedRequest(request.Method, request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString(), ifMatch, body, repeatable));
            return _answer(request);
        }
    }
}

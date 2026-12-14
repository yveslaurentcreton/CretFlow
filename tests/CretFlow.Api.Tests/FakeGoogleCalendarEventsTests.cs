using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Google;
using CretFlow.Connectors.Google.Events;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// The fake's own tests: it behaves as Google does for every call the events client makes, refuses what CretFlow must
// never send, and lets a test act as the owner. Driven through the real client, without the application.
public sealed class FakeGoogleCalendarEventsTests : IDisposable
{
    private const string AccessToken = "synthetic-access-token-1";
    private const string CalendarId = "clients@group.calendar.example";
    private const string OtherCalendarId = "other@group.calendar.example";

    private static readonly Guid FlowId = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid OtherFlowId = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly DateTime Monday = new(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 10, 8, 0, 0, TimeSpan.Zero));
    private readonly FakeGoogleCalendar _google = new();
    private readonly HttpClient _http;
    private readonly GoogleCalendarEventsClient _client;

    public FakeGoogleCalendarEventsTests()
    {
        _google.Clock = _clock;
        _google.Add(CalendarId, "Clients", "owner");
        _google.Add(OtherCalendarId, "Other", "owner");
        _http = new HttpClient(_google.CreateHandler()) { BaseAddress = GoogleCalendarApi.BaseAddress, Timeout = TimeSpan.FromSeconds(1) };
        _client = new GoogleCalendarEventsClient(_http, _clock, NullLogger<GoogleCalendarEventsClient>.Instance);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _http.Dispose();

    [Fact]
    public async Task Insert_OwnId_StoresTheEventAsWrittenWithANewEtag()
    {
        // Arrange
        var body = Body("synthetic-event-1", hour: 9) with
        {
            Location = "Fabrikam, room 2",
            Description = "Organizer: Robin Sample",
            Transparency = GoogleTransparency.Transparent,
            Visibility = GoogleVisibility.Private,
            SourceUrl = new Uri("https://outlook.office365.com/calendar/item/synthetic-event-1"),
        };

        // Act
        var answer = await _client.InsertAsync(AccessToken, CalendarId, body, Token);

        // Assert
        var written = Assert.IsType<GoogleEventAnswer.Written>(answer).Event;
        var stored = Assert.Single(_google.VisibleEvents(CalendarId));
        Assert.Equal(body.Id, stored.Id);
        Assert.Equal(written.ETag, stored.ETag);
        Assert.Equal("confirmed", stored.Status);
        Assert.Equal("Contoso review", stored.Title);
        Assert.Equal(body.Start, stored.Start);
        Assert.Equal(body.End, stored.End);
        Assert.Equal("Fabrikam, room 2", stored.Location);
        Assert.Equal("Organizer: Robin Sample", stored.Description);
        Assert.Equal("transparent", stored.Transparency);
        Assert.Equal("private", stored.Visibility);
        Assert.Equal("https://outlook.office365.com/calendar/item/synthetic-event-1", stored.SourceUrl);
        Assert.False(stored.RemindersUseDefault);
        Assert.Equal(0, stored.ReminderOverrides);
        Assert.Equal("default", stored.EventType);
        Assert.Equal(body.Tags, stored.Tags);
        Assert.Equal(_clock.GetUtcNow(), stored.Updated);
        Assert.Empty(_google.Events(OtherCalendarId));
    }

    [Fact]
    public async Task EveryWrite_Event_GetsANewEtag()
    {
        // Arrange
        var body = Body("synthetic-event-1", hour: 9);

        // Act
        var inserted = Written(await _client.InsertAsync(AccessToken, CalendarId, body, Token));
        var updated = Written(await _client.UpdateAsync(AccessToken, CalendarId, body.Id, body, inserted.ETag!, Token));
        var edited = _google.EditByHand(body.Id, "Renamed by hand").ETag;
        await _client.DeleteAsync(AccessToken, CalendarId, body.Id, Token);
        var deleted = _google.Event(CalendarId, body.Id)!.ETag;

        // Assert
        Assert.Equal(4, new[] { inserted.ETag, updated.ETag, edited, deleted }.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task Insert_IdThatExists_AnswersAlreadyExistsAndKeepsTheEvent()
    {
        // Arrange
        var body = Body("synthetic-event-1", hour: 9);
        await _client.InsertAsync(AccessToken, CalendarId, body, Token);

        // Act
        var again = await _client.InsertAsync(AccessToken, CalendarId, body with { Title = "Second" }, Token);

        // Assert
        Assert.IsType<GoogleEventAnswer.AlreadyExists>(again);
        Assert.Equal("Contoso review", Assert.Single(_google.Events(CalendarId)).Title);
    }

    [Fact]
    public async Task Insert_IdOfACancelledEvent_AnswersAlreadyExists()
    {
        // Arrange
        var body = Body("synthetic-event-1", hour: 9);
        await _client.InsertAsync(AccessToken, CalendarId, body, Token);
        _google.DeleteByHand(body.Id);

        // Act
        var again = await _client.InsertAsync(AccessToken, CalendarId, body, Token);

        // Assert
        Assert.IsType<GoogleEventAnswer.AlreadyExists>(again);
        Assert.Empty(_google.VisibleEvents(CalendarId));
    }

    [Fact]
    public async Task Insert_SameIdOnAnotherCalendar_IsStored()
    {
        // Arrange
        var body = Body("synthetic-event-1", hour: 9);
        await _client.InsertAsync(AccessToken, CalendarId, body, Token);

        // Act
        var other = await _client.InsertAsync(AccessToken, OtherCalendarId, body, Token);

        // Assert
        Assert.IsType<GoogleEventAnswer.Written>(other);
    }

    [Fact]
    public async Task Get_CancelledEvent_IsFoundCancelledAndAnUnknownOneIsNotFound()
    {
        // Arrange
        var body = Body("synthetic-event-1", hour: 9);
        await _client.InsertAsync(AccessToken, CalendarId, body, Token);
        var deleted = _google.DeleteByHand(body.Id);

        // Act
        var found = await _client.GetAsync(AccessToken, CalendarId, body.Id, Token);
        var unknown = await _client.GetAsync(AccessToken, CalendarId, MirrorEventId.For(FlowId, "synthetic-event-2", 0), Token);

        // Assert
        var cancelled = Assert.IsType<GoogleEventAnswer.Found>(found).Event;
        Assert.True(cancelled.IsCancelled);
        Assert.Equal(deleted.ETag, cancelled.ETag);
        Assert.Equal(body.Tags, cancelled.Tags);
        Assert.IsType<GoogleEventAnswer.NotFound>(unknown);
    }

    [Fact]
    public async Task Update_CurrentEtag_ReplacesTheWholeEvent()
    {
        // Arrange
        var body = Body("synthetic-event-1", hour: 9) with { Location = "Fabrikam" };
        var inserted = Written(await _client.InsertAsync(AccessToken, CalendarId, body, Token));
        _clock.Advance(TimeSpan.FromMinutes(5));

        // Act
        var answer = await _client.UpdateAsync(AccessToken, CalendarId, body.Id, Body("synthetic-event-1", hour: 11) with { Title = "[?] Contoso review" }, inserted.ETag!, Token);

        // Assert
        var updated = Written(answer);
        var stored = Assert.Single(_google.Events(CalendarId));
        Assert.Equal(updated.ETag, stored.ETag);
        Assert.Equal("[?] Contoso review", stored.Title);
        Assert.Equal(GoogleEventTime.At(Monday.AddHours(11)), stored.Start);
        Assert.Null(stored.Location);
        Assert.Equal(_clock.GetUtcNow(), stored.Updated);
    }

    [Fact]
    public async Task Update_StaleEtag_AnswersPreconditionFailedAndKeepsTheEvent()
    {
        // Arrange
        var body = Body("synthetic-event-1", hour: 9);
        var inserted = Written(await _client.InsertAsync(AccessToken, CalendarId, body, Token));
        _google.EditByHand(body.Id, "Renamed by hand");

        // Act
        var stale = await _client.UpdateAsync(AccessToken, CalendarId, body.Id, body, inserted.ETag!, Token);
        var fresh = Assert.IsType<GoogleEventAnswer.Found>(await _client.GetAsync(AccessToken, CalendarId, body.Id, Token)).Event;
        var retried = await _client.UpdateAsync(AccessToken, CalendarId, body.Id, body, fresh.ETag!, Token);

        // Assert
        Assert.IsType<GoogleEventAnswer.PreconditionFailed>(stale);
        Assert.IsType<GoogleEventAnswer.Written>(retried);
        Assert.Equal("Contoso review", Assert.Single(_google.Events(CalendarId)).Title);
    }

    [Fact]
    public async Task Update_UnknownId_AnswersNotFound()
    {
        // Act
        var answer = await _client.UpdateAsync(AccessToken, CalendarId, MirrorEventId.For(FlowId, "synthetic-event-1", 0), Body("synthetic-event-1", hour: 9), "\"0000000000000001\"", Token);

        // Assert
        Assert.IsType<GoogleEventAnswer.NotFound>(answer);
        Assert.Empty(_google.Events(CalendarId));
    }

    // Google does not document what an update of a cancelled event does (S-029); the fake has a switch for each reading.
    [Theory]
    [InlineData(CancelledEventUpdate.Revives)]
    [InlineData(CancelledEventUpdate.NotFound)]
    public async Task Update_CancelledEvent_RevivesItOrAnswersNotFoundAsTheSwitchSays(CancelledEventUpdate reading)
    {
        // Arrange
        _google.UpdateOfCancelledEvent = reading;
        var body = Body("synthetic-event-1", hour: 9);
        await _client.InsertAsync(AccessToken, CalendarId, body, Token);
        var deleted = _google.DeleteByHand(body.Id);

        // Act
        var answer = await _client.UpdateAsync(AccessToken, CalendarId, body.Id, body, deleted.ETag, Token);

        // Assert
        if (reading == CancelledEventUpdate.Revives)
        {
            Assert.Equal(GoogleEventStatus.Confirmed, Written(answer).Status);
            Assert.Single(_google.VisibleEvents(CalendarId));
        }
        else
        {
            Assert.IsType<GoogleEventAnswer.NotFound>(answer);
            Assert.Empty(_google.VisibleEvents(CalendarId));
        }
    }

    [Fact]
    public async Task Delete_Event_CancelsItThenAnswersGoneAndAnUnknownIdNotFound()
    {
        // Arrange
        var body = Body("synthetic-event-1", hour: 9);
        await _client.InsertAsync(AccessToken, CalendarId, body, Token);

        // Act
        var first = await _client.DeleteAsync(AccessToken, CalendarId, body.Id, Token);
        var second = await _client.DeleteAsync(AccessToken, CalendarId, body.Id, Token);
        var unknown = await _client.DeleteAsync(AccessToken, CalendarId, MirrorEventId.For(FlowId, "synthetic-event-2", 0), Token);

        // Assert
        Assert.IsType<GoogleEventAnswer.Deleted>(first);
        Assert.IsType<GoogleEventAnswer.Gone>(second);
        Assert.IsType<GoogleEventAnswer.NotFound>(unknown);
        Assert.True(Assert.Single(_google.Events(CalendarId)).IsCancelled);
    }

    [Fact]
    public async Task DeleteByHand_Mirror_GoneFromViewAndADeleteAnswersGone()
    {
        // Arrange
        var body = Body("synthetic-event-1", hour: 9);
        var inserted = Written(await _client.InsertAsync(AccessToken, CalendarId, body, Token));

        // Act
        var deleted = _google.DeleteByHand(body.Id);
        var delete = await _client.DeleteAsync(AccessToken, CalendarId, body.Id, Token);

        // Assert
        Assert.True(deleted.IsCancelled);
        Assert.NotEqual(inserted.ETag, deleted.ETag);
        Assert.Empty(_google.VisibleEvents(CalendarId));
        Assert.IsType<GoogleEventAnswer.Gone>(delete);
        Assert.Throws<InvalidOperationException>(() => _google.DeleteByHand(body.Id));
    }

    [Fact]
    public async Task EditByHand_Mirror_ChangesTheTitleAndTheEtagOnly()
    {
        // Arrange
        var body = Body("synthetic-event-1", hour: 9);
        var inserted = Written(await _client.InsertAsync(AccessToken, CalendarId, body, Token));

        // Act
        var edited = _google.EditByHand(body.Id, "Renamed by hand");

        // Assert
        Assert.Equal("Renamed by hand", edited.Title);
        Assert.NotEqual(inserted.ETag, edited.ETag);
        Assert.Equal(body.Start, edited.Start);
        Assert.Equal(body.Tags, edited.Tags);
        Assert.Empty(_google.WriteTimes(CalendarId).Skip(1));
    }

    [Fact]
    public async Task ListTagged_FlowProperty_ListsOnlyThatFlowsEventsCancelledOnesIncluded()
    {
        // Arrange
        var mine = Body("synthetic-event-1", hour: 9);
        var cancelled = Body("synthetic-event-2", hour: 10);
        var marker = Body("cf-marker", hour: 0) with { Tags = MirrorTags.ForMarker(FlowId) };
        await _client.InsertAsync(AccessToken, CalendarId, mine, Token);
        await _client.InsertAsync(AccessToken, CalendarId, cancelled, Token);
        await _client.InsertAsync(AccessToken, CalendarId, marker, Token);
        await _client.InsertAsync(AccessToken, CalendarId, Body("synthetic-event-3", hour: 11, flowId: OtherFlowId), Token);
        await _client.InsertAsync(AccessToken, OtherCalendarId, Body("synthetic-event-4", hour: 11), Token);
        _google.AddOwnEvent(CalendarId, "Northwind Traders lunch", GoogleEventTime.At(Monday.AddHours(12)), GoogleEventTime.At(Monday.AddHours(13)));
        _google.DeleteByHand(cancelled.Id);

        // Act
        var page = Page(await _client.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(FlowId), Monday, Monday.AddDays(1), null, Token));

        // Assert
        Assert.Equal([marker.Id, mine.Id, cancelled.Id], page.Events.Select(listed => listed.Id));
        Assert.True(page.Events[2].IsCancelled);
        Assert.Null(page.NextPageToken);
    }

    // Google guarantees only the id of a deleted event in a list with showDeleted; the switch lists it that bare.
    [Fact]
    public async Task ListTagged_BareCancelledEvents_AreListedWithTheirIdAndStatusOnly()
    {
        // Arrange
        _google.BareCancelledEventsInLists = true;
        var mine = Body("synthetic-event-1", hour: 9);
        var cancelled = Body("synthetic-event-2", hour: 10);
        await _client.InsertAsync(AccessToken, CalendarId, mine, Token);
        await _client.InsertAsync(AccessToken, CalendarId, cancelled, Token);
        _google.DeleteByHand(cancelled.Id);

        // Act
        var page = Page(await _client.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(FlowId), Monday, Monday.AddDays(1), null, Token));
        var found = Assert.IsType<GoogleEventAnswer.Found>(await _client.GetAsync(AccessToken, CalendarId, cancelled.Id, Token)).Event;

        // Assert
        Assert.Equal([mine.Id, cancelled.Id], page.Events.Select(listed => listed.Id));
        Assert.NotNull(page.Events[0].ETag);
        var bare = page.Events[1];
        Assert.True(bare.IsCancelled);
        Assert.Null(bare.ETag);
        Assert.Null(bare.UpdatedUtc);
        Assert.Null(bare.Start);
        Assert.Null(bare.End);
        Assert.Empty(bare.Tags);
        Assert.NotNull(found.ETag);
        Assert.NotEmpty(found.Tags);
    }

    [Fact]
    public async Task ListTagged_TimeBounds_AreExclusiveOnTheEndAndOnTheStart()
    {
        // Arrange
        var endsAtTimeMin = Body("ends-at-min", hour: 7);
        var overlapsTimeMin = Body("overlaps-min", hour: 7) with { End = GoogleEventTime.At(Monday.AddHours(8).AddMinutes(1)) };
        var startsAtTimeMax = Body("starts-at-max", hour: 17);
        var endsAfterTimeMax = Body("ends-after-max", hour: 16) with { End = GoogleEventTime.At(Monday.AddHours(18)) };
        var allDayInside = Body("all-day", hour: 0) with { Start = GoogleEventTime.OnDate(DateOnly.FromDateTime(Monday)), End = GoogleEventTime.OnDate(DateOnly.FromDateTime(Monday).AddDays(1)) };
        var dayBefore = Body("day-before", hour: 0) with { Start = GoogleEventTime.OnDate(DateOnly.FromDateTime(Monday).AddDays(-1)), End = GoogleEventTime.OnDate(DateOnly.FromDateTime(Monday)) };
        foreach (var body in new[] { endsAtTimeMin, overlapsTimeMin, startsAtTimeMax, endsAfterTimeMax, allDayInside, dayBefore })
        {
            Written(await _client.InsertAsync(AccessToken, CalendarId, body, Token));
        }

        // Act
        var page = Page(await _client.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(FlowId), Monday.AddHours(8), Monday.AddHours(17), null, Token));

        // Assert
        Assert.Equal(
            new[] { allDayInside.Id, overlapsTimeMin.Id, endsAfterTimeMax.Id }.Order(StringComparer.Ordinal),
            page.Events.Select(listed => listed.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ListTagged_MoreEventsThanAPage_PagesWithTokens()
    {
        // Arrange
        _google.EventsPageSize = 2;
        var ids = new List<string>();
        for (var index = 0; index < 5; index++)
        {
            var body = Body($"synthetic-event-{index}", hour: 8 + index);
            ids.Add(body.Id);
            await _client.InsertAsync(AccessToken, CalendarId, body, Token);
        }

        // Act
        var listed = new List<string>();
        var pages = 0;
        string? pageToken = null;
        do
        {
            var page = Page(await _client.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(FlowId), Monday, Monday.AddDays(1), pageToken, Token));
            listed.AddRange(page.Events.Select(listed => listed.Id));
            pageToken = page.NextPageToken;
            pages++;
        }
        while (pageToken is not null);

        // Assert
        Assert.Equal(3, pages);
        Assert.Equal(ids, listed);
    }

    [Fact]
    public async Task List_WithoutShowDeletedAndWithMaxResults_LeavesCancelledEventsOutAndCutsThePage()
    {
        // Arrange
        var bodies = Enumerable.Range(0, 3).Select(index => Body($"synthetic-event-{index}", hour: 9 + index)).ToList();
        foreach (var body in bodies)
        {
            await _client.InsertAsync(AccessToken, CalendarId, body, Token);
        }

        _google.DeleteByHand(bodies[0].Id);

        // Act
        using var response = await SendAsync(HttpMethod.Get, $"events?privateExtendedProperty={Uri.EscapeDataString(MirrorTags.FlowFilter(FlowId))}&maxResults=1");

        // Assert
        using var page = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        Assert.Equal([bodies[1].Id], page.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()));
        Assert.True(page.RootElement.TryGetProperty("nextPageToken", out _));
    }

    [Theory]
    [InlineData("timeMin=2026-12-14T08:00:00")]
    [InlineData("timeMin=2026-12-14T09:00:00Z&timeMax=2026-12-14T08:00:00Z")]
    [InlineData("privateExtendedProperty=cf.flow")]
    [InlineData("maxResults=0")]
    [InlineData("pageToken=synthetic-unreadable-value")]
    public async Task List_InvalidQuery_IsRefused(string query)
    {
        // Act
        using var response = await SendAsync(HttpMethod.Get, $"events?{query}");

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AddOwnEvent_Untagged_IsVisibleButNeverListedAsAFlowsEvent()
    {
        // Act
        var own = _google.AddOwnEvent(CalendarId, "Northwind Traders lunch", GoogleEventTime.At(Monday.AddHours(12)), GoogleEventTime.At(Monday.AddHours(13)));
        var page = Page(await _client.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(FlowId), Monday, Monday.AddDays(1), null, Token));
        var found = await _client.GetAsync(AccessToken, CalendarId, own.Id, Token);

        // Assert
        Assert.Empty(page.Events);
        Assert.Empty(own.Tags);
        Assert.Equal([own.Id], _google.VisibleEvents(CalendarId).Select(visible => visible.Id));
        Assert.Empty(Assert.IsType<GoogleEventAnswer.Found>(found).Event.Tags);
        Assert.Empty(_google.WriteTimes(CalendarId));
    }

    [Fact]
    public async Task AddOwnEvent_WithAnotherFlowsTags_IsListedForThatFlowOnly()
    {
        // Act
        var tagged = _google.AddOwnEvent(CalendarId, "Fabrikam sync", GoogleEventTime.At(Monday.AddHours(12)), GoogleEventTime.At(Monday.AddHours(13)), MirrorTags.ForMirror(OtherFlowId, "synthetic-event-9"));
        var mine = Page(await _client.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(FlowId), Monday, Monday.AddDays(1), null, Token));
        var other = Page(await _client.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(OtherFlowId), Monday, Monday.AddDays(1), null, Token));

        // Assert
        Assert.Empty(mine.Events);
        Assert.Equal([tagged.Id], other.Events.Select(listed => listed.Id));
    }

    [Fact]
    public async Task Purge_CancelledEvent_IsNoLongerFoundOrListed()
    {
        // Arrange
        var body = Body("synthetic-event-1", hour: 9);
        await _client.InsertAsync(AccessToken, CalendarId, body, Token);
        _google.DeleteByHand(body.Id);

        // Act
        _google.Purge(body.Id);

        // Assert
        Assert.IsType<GoogleEventAnswer.NotFound>(await _client.GetAsync(AccessToken, CalendarId, body.Id, Token));
        Assert.Empty(Page(await _client.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(FlowId), Monday, Monday.AddDays(1), null, Token)).Events);
    }

    [Theory]
    [InlineData(GoogleFault.RateLimited, typeof(GoogleEventAnswer.RateLimited))]
    [InlineData(GoogleFault.RateLimitExceeded, typeof(GoogleEventAnswer.RateLimited))]
    [InlineData(GoogleFault.UserRateLimitExceeded, typeof(GoogleEventAnswer.RateLimited))]
    [InlineData(GoogleFault.QuotaExceeded, typeof(GoogleEventAnswer.QuotaExceeded))]
    [InlineData(GoogleFault.Unauthorized, typeof(GoogleEventAnswer.Unauthorized))]
    [InlineData(GoogleFault.Unavailable, typeof(GoogleEventAnswer.Unavailable))]
    [InlineData(GoogleFault.Timeout, typeof(GoogleEventAnswer.Unavailable))]
    public async Task FailNext_Fault_AnswersItOnceAndCarriesNothingOut(GoogleFault fault, Type expected)
    {
        // Arrange
        var body = Body("synthetic-event-1", hour: 9);
        _google.FailNext(fault);

        // Act
        var failed = await _client.InsertAsync(AccessToken, CalendarId, body, Token);
        var afterwards = await _client.InsertAsync(AccessToken, CalendarId, body, Token);

        // Assert
        Assert.IsType(expected, failed);
        Assert.IsType<GoogleEventAnswer.Written>(afterwards);
        Assert.Single(_google.Events(CalendarId));
    }

    [Fact]
    public async Task FailNext_ForOneMethodWithRetryAfter_SparesOtherRequestsAndGivesTheWait()
    {
        // Arrange
        var body = Body("synthetic-event-1", hour: 9);
        var inserted = Written(await _client.InsertAsync(AccessToken, CalendarId, body, Token));
        _google.FailNext(GoogleFault.UserRateLimitExceeded, HttpMethod.Put, times: 2, retryAfter: TimeSpan.FromSeconds(8));

        // Act
        var read = await _client.GetAsync(AccessToken, CalendarId, body.Id, Token);
        var first = await _client.UpdateAsync(AccessToken, CalendarId, body.Id, body, inserted.ETag!, Token);
        var second = await _client.UpdateAsync(AccessToken, CalendarId, body.Id, body, inserted.ETag!, Token);
        var third = await _client.UpdateAsync(AccessToken, CalendarId, body.Id, body, inserted.ETag!, Token);

        // Assert
        Assert.IsType<GoogleEventAnswer.Found>(read);
        Assert.Equal(TimeSpan.FromSeconds(8), Assert.IsType<GoogleEventAnswer.RateLimited>(first).RetryAfter);
        Assert.IsType<GoogleEventAnswer.RateLimited>(second);
        Assert.IsType<GoogleEventAnswer.Written>(third);
    }

    [Fact]
    public async Task AcceptsToken_RefusedToken_AnswersUnauthorized()
    {
        // Arrange
        _google.AcceptsToken = token => token == "synthetic-access-token-2";

        // Act
        var answer = await _client.GetAsync(AccessToken, CalendarId, MirrorEventId.For(FlowId, "synthetic-event-1", 0), Token);

        // Assert
        Assert.IsType<GoogleEventAnswer.Unauthorized>(answer);
    }

    [Fact]
    public async Task DeletedCalendar_EveryEventsCallAndCalendarsGet_AnswerNotFound()
    {
        // Arrange
        var body = Body("synthetic-event-1", hour: 9);
        var inserted = Written(await _client.InsertAsync(AccessToken, CalendarId, body, Token));
        var calendars = new GoogleCalendarListClient(_http, NullLogger<GoogleCalendarListClient>.Instance);
        _google.Delete(CalendarId);

        // Act
        GoogleEventAnswer[] answers =
        [
            await _client.InsertAsync(AccessToken, CalendarId, Body("synthetic-event-2", hour: 10), Token),
            await _client.GetAsync(AccessToken, CalendarId, body.Id, Token),
            await _client.UpdateAsync(AccessToken, CalendarId, body.Id, body, inserted.ETag!, Token),
            await _client.DeleteAsync(AccessToken, CalendarId, body.Id, Token),
            await _client.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(FlowId), Monday, Monday.AddDays(1), null, Token),
        ];
        var calendar = await calendars.GetCalendarAsync(AccessToken, CalendarId, CalendarAccess.Created, Token);

        // Assert
        Assert.All(answers, answer => Assert.IsType<GoogleEventAnswer.NotFound>(answer));
        Assert.IsType<GoogleCalendarAnswer.NotFound>(calendar);
    }

    [Theory]
    [InlineData("POST", "events", null, """{"id":"abcdefgh","start":{"date":"2026-12-14"},"end":{"date":"2026-12-15"}}""", "sendUpdates=none")]
    [InlineData("POST", "events?sendUpdates=all", null, """{"id":"abcdefgh","start":{"date":"2026-12-14"},"end":{"date":"2026-12-15"}}""", "sendUpdates=none")]
    [InlineData("POST", "events?sendUpdates=none", null, """{"id":"abcdefgh","start":{"date":"2026-12-14"},"end":{"date":"2026-12-15"},"attendees":[]}""", "no attendees")]
    [InlineData("PUT", "events/abcdefgh?sendUpdates=none", null, """{"start":{"date":"2026-12-14"},"end":{"date":"2026-12-15"}}""", "If-Match")]
    [InlineData("PUT", "events/abcdefgh?sendUpdates=externalOnly", "\"1\"", """{"start":{"date":"2026-12-14"},"end":{"date":"2026-12-15"}}""", "sendUpdates=none")]
    [InlineData("PUT", "events/abcdefgh?sendUpdates=none", "\"1\"", """{"start":{"date":"2026-12-14"},"end":{"date":"2026-12-15"},"attendees":[{"email":"alex@example.com"}]}""", "no attendees")]
    [InlineData("DELETE", "events/abcdefgh", null, null, "sendUpdates=none")]
    public async Task EveryWrite_BreakingCretFlowsRules_IsRefusedWith400AndRecorded(string method, string path, string? ifMatch, string? body, string rule)
    {
        // Arrange
        var existing = _google.AddOwnEvent(CalendarId, "Northwind Traders lunch", GoogleEventTime.At(Monday.AddHours(12)), GoogleEventTime.At(Monday.AddHours(13)));

        // Act
        using var response = await SendAsync(new HttpMethod(method), path.Replace("abcdefgh", existing.Id, StringComparison.Ordinal), body, ifMatch);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var violation = Assert.Single(_google.Violations);
        Assert.Equal(rule, violation.Rule);
        Assert.Equal(method, violation.Request.Method.Method);
        Assert.Equal(existing.ETag, Assert.Single(_google.Events(CalendarId)).ETag);
    }

    [Fact]
    public async Task EveryWrite_OfTheClient_BreaksNoRule()
    {
        // Arrange
        var body = Body("synthetic-event-1", hour: 9);

        // Act
        var inserted = Written(await _client.InsertAsync(AccessToken, CalendarId, body, Token));
        await _client.UpdateAsync(AccessToken, CalendarId, body.Id, body, inserted.ETag!, Token);
        await _client.DeleteAsync(AccessToken, CalendarId, body.Id, Token);

        // Assert
        Assert.Empty(_google.Violations);
    }

    [Fact]
    public async Task Insert_TagsOverGooglesLimits_AreStoredAsGoogleWould()
    {
        // Arrange
        var resource = $$"""{"id":"abcdefgh","start":{"date":"2026-12-14"},"end":{"date":"2026-12-15"},"extendedProperties":{"private":{"{{new string('k', 45)}}":"dropped","cf.flow":"{{new string('v', 1030)}}"} } }""";

        // Act
        using var response = await SendAsync(HttpMethod.Post, "events?sendUpdates=none", resource);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = Assert.Single(_google.Events(CalendarId));
        Assert.Equal(["cf.flow"], stored.Tags.Keys);
        Assert.Equal(1024, stored.Tags["cf.flow"].Length);
    }

    [Theory]
    [InlineData("""{"id":"abcdefgh","start":{"date":"2026-12-15"},"end":{"date":"2026-12-14"}}""", "timeRangeEmpty")]
    [InlineData("""{"id":"abcdefgh","start":{"dateTime":"2026-12-14T09:00:00"},"end":{"dateTime":"2026-12-14T10:00:00Z"}}""", "required")]
    [InlineData("""{"id":"abcdefgh"}""", "required")]
    [InlineData("""{"id":"ABCDEFGH","start":{"date":"2026-12-14"},"end":{"date":"2026-12-15"}}""", "invalid")]
    [InlineData("synthetic-unreadable-value", "parseError")]
    public async Task Insert_BodyGoogleRefuses_Answers400(string resource, string reason)
    {
        // Act
        using var response = await SendAsync(HttpMethod.Post, "events?sendUpdates=none", resource);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(reason, await response.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
        Assert.Empty(_google.Events(CalendarId));
        Assert.Empty(_google.Violations);
    }

    [Fact]
    public async Task WriteTimes_Calendar_RecordsEveryWriteOnTheClockAndNoRead()
    {
        // Arrange
        var body = Body("synthetic-event-1", hour: 9);
        var start = _clock.GetUtcNow();

        // Act
        var inserted = Written(await _client.InsertAsync(AccessToken, CalendarId, body, Token));
        _clock.Advance(TimeSpan.FromMilliseconds(300));
        await _client.GetAsync(AccessToken, CalendarId, body.Id, Token);
        await _client.UpdateAsync(AccessToken, CalendarId, body.Id, body, inserted.ETag!, Token);
        _clock.Advance(TimeSpan.FromSeconds(2));
        await _client.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(FlowId), Monday, Monday.AddDays(1), null, Token);
        await _client.DeleteAsync(AccessToken, CalendarId, body.Id, Token);
        await _client.InsertAsync(AccessToken, OtherCalendarId, body, Token);

        // Assert
        Assert.Equal([start, start.AddMilliseconds(300), start.AddMilliseconds(2300)], _google.WriteTimes(CalendarId));
        Assert.Single(_google.WriteTimes(OtherCalendarId));
    }

    private static GoogleEventBody Body(string source, int hour, Guid? flowId = null) => new()
    {
        Id = MirrorEventId.For(flowId ?? FlowId, source, 0),
        Title = "Contoso review",
        Start = GoogleEventTime.At(Monday.AddHours(hour)),
        End = GoogleEventTime.At(Monday.AddHours(hour + 1)),
        Tags = MirrorTags.ForMirror(flowId ?? FlowId, source),
    };

    private static GoogleEvent Written(GoogleEventAnswer answer) => Assert.IsType<GoogleEventAnswer.Written>(answer).Event;

    private static GoogleEventPage Page(GoogleEventAnswer answer) => Assert.IsType<GoogleEventPage>(answer);

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? body = null, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, $"calendar/v3/calendars/{Uri.EscapeDataString(CalendarId)}/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AccessToken);
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        return await _http.SendAsync(request, Token);
    }
}

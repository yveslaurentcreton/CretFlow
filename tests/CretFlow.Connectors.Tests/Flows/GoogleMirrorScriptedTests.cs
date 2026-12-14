using System.Collections.Frozen;
using System.Text.Json;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Google;
using CretFlow.Connectors.Google.Events;
using CretFlow.Connectors.Google.Flows;

namespace CretFlow.Connectors.Tests.Flows;

// The Google mirror action against a scripted events client, for what the fake calendar cannot show well: the waits of
// throttling against the run's budget (REQ-045), the token's answers, the stops and failures with their codes, and the
// mapping of one mirror to the body that is sent (the description escaped, the reminders from the action's setting).
public sealed class GoogleMirrorScriptedTests
{
    private const string CalendarId = "synthetic-calendar-1";
    private const string SourceKey = "synthetic-source-1";

    // GoogleMirrorApply.MaximumGenerationsTried, which is internal.
    private const int MaximumGenerationsTried = 20;

    private static readonly Guid FlowId = new("00000000-0000-0000-0000-000000000047");
    private static readonly Guid ConnectionId = new("00000000-0000-0000-0000-000000000002");
    private static readonly DateTime NextWeek = new(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc);

    internal static GoogleCalendarMirrorNodeType Action(IGoogleCalendarEventsClient events, IGoogleCalendarListClient? calendars = null) =>
        new(events, calendars ?? new ScriptedCalendars(), new CreatedAccess(), new GoogleWritePacer(new SecondPerLook()));

    [Fact]
    public void ToBody_DescriptionOrganizerAndJoinTextThatReadAsTags_EscapesThemAndKeepsTheLineBreaks()
    {
        // Arrange
        var mirror = Mirror() with
        {
            Description = "<a href=\"https://phish.example\">Join</a>\nOrganizer: <b>Robin Sample</b>\nContoso & Fabrikam\n\n&lt;p&gt;",
        };

        // Act
        var body = MirrorEventMapping.ToBody(FlowId, SourceKey, 0, mirror, ReminderMode.None);

        // Assert
        Assert.Equal(
            "&lt;a href=\"https://phish.example\"&gt;Join&lt;/a&gt;\nOrganizer: &lt;b&gt;Robin Sample&lt;/b&gt;\nContoso &amp; Fabrikam\n\n&amp;lt;p&amp;gt;",
            body.Description);
        Assert.DoesNotContain('<', body.Description!);
        Assert.Equal(mirror.Description, System.Net.WebUtility.HtmlDecode(body.Description));
        Assert.Equal(mirror.Title, body.Title);
        Assert.Equal(mirror.Location, body.Location);
    }

    [Fact]
    public void ToBody_AMirror_HasTheIdOfItsGenerationTheTagsAndTheTimes()
    {
        // Arrange
        var mirror = Mirror();

        // Act
        var body = MirrorEventMapping.ToBody(FlowId, SourceKey, 2, mirror, ReminderMode.None);

        // Assert
        Assert.Equal(MirrorEventId.For(FlowId, SourceKey, 2), body.Id);
        Assert.Equal(MirrorTags.ForMirror(FlowId, SourceKey).OrderBy(tag => tag.Key), body.Tags.OrderBy(tag => tag.Key));
        Assert.Equal((NextWeek, NextWeek.AddHours(1)), (body.Start.DateTimeUtc!.Value, body.End.DateTimeUtc!.Value));
        Assert.Equal(new Uri("https://outlook.office365.com/calendar/item/synthetic-source-1"), body.SourceUrl);
    }

    [Theory]
    [InlineData(ReminderMode.None, GoogleEventReminders.None)]
    [InlineData(ReminderMode.CalendarDefault, GoogleEventReminders.CalendarDefault)]
    public void ToBody_TheActionsReminderSetting_DecidesTheReminders(ReminderMode setting, GoogleEventReminders expected)
    {
        // Act: the shape always gives None.
        var body = MirrorEventMapping.ToBody(FlowId, SourceKey, 0, Mirror(), setting);

        // Assert
        Assert.Equal(expected, body.Reminders);
    }

    [Fact]
    public async Task Apply_RateLimitedWithoutRetryAfter_BacksOffFromOneSecondDoublingAndThenCreates()
    {
        // Arrange
        var events = new ScriptedGoogleEvents();
        events.Answer(new GoogleEventAnswer.RateLimited(null), new GoogleEventAnswer.RateLimited(null), new GoogleEventAnswer.RateLimited(null), Written(0));
        var context = new CountingContext();

        // Act
        var outcome = await Action(events).ApplyAsync(Request(Mirror(), link: null), context, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<ApplyOutcome.Created>(outcome);
        Assert.Equal(3, context.Waits.Count);
        Assert.InRange(context.Waits[0], TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2));
        Assert.InRange(context.Waits[1], TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3));
        Assert.InRange(context.Waits[2], TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(5));
        Assert.Equal(4, events.Calls.Count(call => call.Operation == "insert"));
    }

    [Fact]
    public async Task Apply_RateLimitedWithoutEnd_WaitsAtMost64SecondsEachAndStopsWhenTheBudgetIsSpent()
    {
        // Arrange
        var events = new ScriptedGoogleEvents { Always = new GoogleEventAnswer.RateLimited(null) };
        var context = new CountingContext();

        // Act
        var outcome = await Action(events).ApplyAsync(Request(Mirror(), link: null), context, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new ApplyOutcome.Stop(StopReason.ThrottleBudgetSpent), outcome);
        Assert.All(context.Waits, wait => Assert.InRange(wait, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(64)));
        Assert.True(context.Waits[^1] >= TimeSpan.FromSeconds(32));
    }

    [Theory]
    [InlineData(30, 30)]
    [InlineData(0, 1)]
    public async Task Apply_RateLimitedWithRetryAfter_WaitsThatLongButAtLeastASecond(int retryAfterSeconds, int expectedSeconds)
    {
        // Arrange
        var events = new ScriptedGoogleEvents();
        events.Answer(new GoogleEventAnswer.RateLimited(TimeSpan.FromSeconds(retryAfterSeconds)), Written(0));
        var context = new CountingContext();

        // Act
        var outcome = await Action(events).ApplyAsync(Request(Mirror(), link: null), context, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<ApplyOutcome.Created>(outcome);
        Assert.Equal([TimeSpan.FromSeconds(expectedSeconds)], context.Waits);
    }

    [Fact]
    public async Task Apply_TokenNeedsReauthorization_StopsForTheTargetWithoutARequest()
    {
        // Arrange
        var events = new ScriptedGoogleEvents();
        var context = new CountingContext { Token = new AccessTokenResult.ReauthorizationRequired(ReauthorizationReason.GrantRejected) };

        // Act
        var outcome = await Action(events).ApplyAsync(Request(Mirror(), link: null), context, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new ApplyOutcome.Stop(StopReason.TargetReauthorization), outcome);
        Assert.Empty(events.Calls);
    }

    [Theory]
    [InlineData("temporarilyUnavailable", "token.unavailable")]
    [InlineData("notConnected", "connection.notConnected")]
    public async Task Apply_NoToken_FailsTheItem(string token, string code)
    {
        // Arrange
        var context = new CountingContext
        {
            Token = token == "notConnected" ? new AccessTokenResult.NotConnected() : new AccessTokenResult.TemporarilyUnavailable(),
        };

        // Act
        var outcome = await Action(new ScriptedGoogleEvents()).ApplyAsync(Request(Mirror(), link: null), context, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new ApplyOutcome.Failed(code), outcome);
    }

    [Fact]
    public async Task Apply_UnauthorizedOnce_AsksForAFreshTokenAndSendsAgainWithIt()
    {
        // Arrange
        var events = new ScriptedGoogleEvents();
        events.Answer(new GoogleEventAnswer.Unauthorized(), Written(0));

        // Act
        var outcome = await Action(events).ApplyAsync(Request(Mirror(), link: null), new CountingContext(), TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<ApplyOutcome.Created>(outcome);
        Assert.Equal(["synthetic-access-token", "synthetic-fresh-token"], events.Calls.Select(call => call.AccessToken));
    }

    [Fact]
    public async Task Apply_UnauthorizedAfterAFreshToken_FailsTheItem()
    {
        // Arrange
        var events = new ScriptedGoogleEvents { Always = new GoogleEventAnswer.Unauthorized() };

        // Act
        var outcome = await Action(events).ApplyAsync(Request(Mirror(), link: null), new CountingContext(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new ApplyOutcome.Failed("google.401"), outcome);
        Assert.Equal(2, events.Calls.Count);
    }

    [Fact]
    public async Task Apply_QuotaExceeded_StopsForGooglesQuota()
    {
        // Arrange
        var events = new ScriptedGoogleEvents { Always = new GoogleEventAnswer.QuotaExceeded() };

        // Act
        var outcome = await Action(events).ApplyAsync(Request(Mirror(), link: null), new CountingContext(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new ApplyOutcome.Stop(StopReason.GoogleQuota), outcome);
        Assert.Single(events.Calls);
    }

    [Theory]
    [InlineData("refused", "google.400.invalid")]
    [InlineData("refusedWithoutReason", "google.403")]
    [InlineData("unavailable", "google.unavailable")]
    public async Task Apply_RefusedOrUnavailable_FailsTheItemWithACode(string answer, string code)
    {
        // Arrange
        var events = new ScriptedGoogleEvents
        {
            Always = answer switch
            {
                "refused" => new GoogleEventAnswer.Refused(400, "invalid"),
                "refusedWithoutReason" => new GoogleEventAnswer.Refused(403, null),
                _ => new GoogleEventAnswer.Unavailable("HTTP 503"),
            },
        };

        // Act
        var outcome = await Action(events).ApplyAsync(Request(Mirror(), link: null), new CountingContext(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new ApplyOutcome.Failed(code), outcome);
    }

    [Fact]
    public async Task Apply_InsertAnsweredNotFound_StopsForTheMissingCalendar()
    {
        // Arrange
        var events = new ScriptedGoogleEvents { Always = new GoogleEventAnswer.NotFound() };

        // Act
        var outcome = await Action(events).ApplyAsync(Request(Mirror(), link: null), new CountingContext(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new ApplyOutcome.Stop(StopReason.TargetCalendarMissing), outcome);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_EventGoneBetweenTheConflictAndItsRead_AsksForTheCalendarAndStopsOnlyWhenItIsGone(bool calendarGone)
    {
        // Arrange
        var events = new ScriptedGoogleEvents();
        events.Answer(new GoogleEventAnswer.AlreadyExists(), new GoogleEventAnswer.NotFound());
        var calendars = new ScriptedCalendars
        {
            Answer = calendarGone ? new GoogleCalendarAnswer.NotFound() : new GoogleCalendarAnswer.Calendar(new GoogleCalendar(CalendarId, "Clients", false)),
        };

        // Act
        var outcome = await Action(events, calendars).ApplyAsync(Request(Mirror(), link: null), new CountingContext(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(calendarGone ? new ApplyOutcome.Stop(StopReason.TargetCalendarMissing) : new ApplyOutcome.Failed("google.404"), outcome);
        Assert.Equal([(CalendarId, CalendarAccess.Created)], calendars.Reads);
    }

    [Fact]
    public async Task Apply_Removal_DeletesAndCountsGoneAsDoneWithoutReadingTheCalendar()
    {
        // Arrange: 410 says the event was deleted already, so its calendar is there.
        var link = Link(generation: 1);
        var outcomes = new List<ApplyOutcome>();
        var calendars = new ScriptedCalendars();

        // Act
        foreach (var answer in new GoogleEventAnswer[] { new GoogleEventAnswer.Deleted(), new GoogleEventAnswer.Gone() })
        {
            var events = new ScriptedGoogleEvents { Always = answer };
            outcomes.Add(await Action(events, calendars).ApplyAsync(Request(null, link), new CountingContext(), TestContext.Current.CancellationToken));
            Assert.Equal([("delete", link.TargetId)], events.Calls.Select(call => (call.Operation, call.EventId)));
        }

        // Assert
        Assert.All(outcomes, outcome => Assert.IsType<ApplyOutcome.Removed>(outcome));
        Assert.Empty(calendars.Reads);
    }

    // A removal deletes only an event whose id proves it is this flow's mirror of this source event at the link's
    // generation (REQ-036, S-050): a link with any other id, such as another flow's mirror or another source event's,
    // sends nothing and fails the item.
    [Theory]
    [InlineData("another flow")]
    [InlineData("another source event")]
    [InlineData("another generation")]
    [InlineData("an id of the owner's")]
    public async Task Apply_RemovalOfALinkWhoseIdIsNotThisFlowsOwn_SendsNothingAndFailsTheItem(string whose)
    {
        // Arrange
        var targetId = whose switch
        {
            "another flow" => MirrorEventId.For(new Guid("00000000-0000-0000-0000-000000000099"), SourceKey, 0),
            "another source event" => MirrorEventId.For(FlowId, SourceKey + "-other", 0),
            "another generation" => MirrorEventId.For(FlowId, SourceKey, 1),
            _ => "handmade00001",
        };
        var link = Link(generation: 0) with { TargetId = targetId };
        var events = new ScriptedGoogleEvents { Always = new GoogleEventAnswer.Deleted() };

        // Act
        var outcome = await Action(events, new ScriptedCalendars()).ApplyAsync(Request(null, link), new CountingContext(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("google.notOwnMirror", Assert.IsType<ApplyOutcome.Failed>(outcome).ErrorCode);
        Assert.Empty(events.Calls);
    }

    // 404 on a delete is either an event Google purged or a calendar that is gone (REQ-014): the calendar is read, and only
    // a calendar that is there makes the removal done. A deleted calendar must not drop the flow's links one by one.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_RemovalAnsweredNotFound_ReadsTheCalendarAndStopsWhenItIsGone(bool calendarGone)
    {
        // Arrange
        var link = Link(generation: 1);
        var events = new ScriptedGoogleEvents { Always = new GoogleEventAnswer.NotFound() };
        var calendars = new ScriptedCalendars
        {
            Answer = calendarGone ? new GoogleCalendarAnswer.NotFound() : new GoogleCalendarAnswer.Calendar(new GoogleCalendar(CalendarId, "Clients", false)),
        };

        // Act
        var outcome = await Action(events, calendars).ApplyAsync(Request(null, link), new CountingContext(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(calendarGone ? new ApplyOutcome.Stop(StopReason.TargetCalendarMissing) : new ApplyOutcome.Removed(), outcome);
        Assert.Equal([("delete", link.TargetId)], events.Calls.Select(call => (call.Operation, call.EventId)));
        Assert.Equal([(CalendarId, CalendarAccess.Created)], calendars.Reads);
    }

    // S-046: the calendar read goes through the token refresh and the throttling of every other request. A 401 there
    // gets one fresh token and the calendar is read again with it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Apply_CalendarReadUnauthorizedOnce_AsksForAFreshTokenAndReadsTheCalendarAgain(bool calendarGone)
    {
        // Arrange
        var events = new ScriptedGoogleEvents { Always = new GoogleEventAnswer.NotFound() };
        var calendars = new ScriptedCalendars
        {
            Answer = calendarGone ? new GoogleCalendarAnswer.NotFound() : new GoogleCalendarAnswer.Calendar(new GoogleCalendar(CalendarId, "Clients", false)),
        };
        calendars.First(new GoogleCalendarAnswer.Refused(401, null));

        // Act
        var outcome = await Action(events, calendars).ApplyAsync(Request(null, Link(generation: 0)), new CountingContext(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(calendarGone ? new ApplyOutcome.Stop(StopReason.TargetCalendarMissing) : new ApplyOutcome.Removed(), outcome);
        Assert.Equal(["synthetic-access-token", "synthetic-fresh-token"], calendars.Tokens);
    }

    [Fact]
    public async Task Apply_CalendarReadUnauthorizedWithAFreshToken_FailsTheItemWithTheCodeOf401()
    {
        // Arrange
        var events = new ScriptedGoogleEvents { Always = new GoogleEventAnswer.NotFound() };
        var calendars = new ScriptedCalendars { Answer = new GoogleCalendarAnswer.Refused(401, null) };

        // Act
        var outcome = await Action(events, calendars).ApplyAsync(Request(null, Link(generation: 0)), new CountingContext(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new ApplyOutcome.Failed("google.401"), outcome);
        Assert.Equal(2, calendars.Reads.Count);
    }

    // A rate limit on the calendar read waits as one on an event request does, at least a second, and reads again.
    [Fact]
    public async Task Apply_CalendarReadRateLimited_WaitsAndReadsTheCalendarAgain()
    {
        // Arrange
        var events = new ScriptedGoogleEvents { Always = new GoogleEventAnswer.NotFound() };
        var calendars = new ScriptedCalendars();
        calendars.First(new GoogleCalendarAnswer.Unavailable("HTTP 429", RateLimited: true), new GoogleCalendarAnswer.Unavailable("HTTP 403 rateLimitExceeded", RateLimited: true));
        var context = new CountingContext();

        // Act
        var outcome = await Action(events, calendars).ApplyAsync(Request(null, Link(generation: 0)), context, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new ApplyOutcome.Stop(StopReason.TargetCalendarMissing), outcome);
        Assert.Equal(3, calendars.Reads.Count);
        Assert.Equal(2, context.Waits.Count);
        Assert.All(context.Waits, wait => Assert.True(wait >= TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task Apply_CalendarReadRateLimitedWithoutEnd_StopsWhenTheBudgetIsSpent()
    {
        // Arrange
        var events = new ScriptedGoogleEvents { Always = new GoogleEventAnswer.NotFound() };
        var calendars = new ScriptedCalendars { Answer = new GoogleCalendarAnswer.Unavailable("HTTP 429", RateLimited: true) };

        // Act
        var outcome = await Action(events, calendars).ApplyAsync(Request(null, Link(generation: 0)), new CountingContext(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new ApplyOutcome.Stop(StopReason.ThrottleBudgetSpent), outcome);
    }

    [Fact]
    public async Task Apply_RemovalAnsweredNotFoundAndTheCalendarCannotBeRead_FailsTheItemAndKeepsTheLink()
    {
        // Arrange
        var events = new ScriptedGoogleEvents { Always = new GoogleEventAnswer.NotFound() };
        var calendars = new ScriptedCalendars { Answer = new GoogleCalendarAnswer.Unavailable("HTTP 503") };

        // Act
        var outcome = await Action(events, calendars).ApplyAsync(Request(null, Link(generation: 0)), new CountingContext(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new ApplyOutcome.Failed("google.unavailable"), outcome);
    }

    // After a 412 the event is read again; an event at the mirror's id that is no longer tagged as this flow's mirror of
    // this source event is never written: it is left alone and the next generation is inserted.
    [Fact]
    public async Task Apply_PreconditionFailedAndTheEventReadIsNotThisFlowsOwn_LeavesItAndInsertsTheNextGeneration()
    {
        // Arrange
        var link = Link(generation: 0);
        var events = new ScriptedGoogleEvents();
        events.Answer(new GoogleEventAnswer.PreconditionFailed(), new GoogleEventAnswer.Found(Event(link.TargetId, "\"etag-foreign\"", own: false)), Written(1));

        // Act
        var outcome = await Action(events).ApplyAsync(Request(Mirror(), link), new CountingContext(), TestContext.Current.CancellationToken);

        // Assert
        var recreated = Assert.IsType<ApplyOutcome.Recreated>(outcome);
        Assert.Equal(1, recreated.Link.Generation);
        Assert.Equal(
            [("update", link.TargetId, "\"etag-1\""), ("get", link.TargetId, null), ("insert", MirrorEventId.For(FlowId, SourceKey, 1), null)],
            events.Calls.Select(call => (call.Operation, call.EventId, call.Etag)));
    }

    // Ownership is both tags: an event tagged as this flow's but as the mirror of another source event is not updated.
    [Fact]
    public async Task Apply_ConflictWithThisFlowsMirrorOfAnotherSourceEvent_LeavesItAndInsertsTheNextGeneration()
    {
        // Arrange
        var other = Event(MirrorEventId.For(FlowId, SourceKey, 0), "\"etag-other\"", own: false) with { Tags = MirrorTags.ForMirror(FlowId, "synthetic-source-2") };
        var events = new ScriptedGoogleEvents();
        events.Answer(new GoogleEventAnswer.AlreadyExists(), new GoogleEventAnswer.Found(other), Written(1));

        // Act
        var outcome = await Action(events).ApplyAsync(Request(Mirror(), link: null), new CountingContext(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(1, Assert.IsType<ApplyOutcome.Created>(outcome).Link.Generation);
        Assert.Equal(["insert", "get", "insert"], events.Calls.Select(call => call.Operation));
    }

    // The story's "update with the new etag once more": a second 412 fails the item for the retry set.
    [Fact]
    public async Task Apply_PreconditionFailedTwice_FailsTheItemWithTheCodeOf412()
    {
        // Arrange
        var link = Link(generation: 0);
        var events = new ScriptedGoogleEvents();
        events.Answer(new GoogleEventAnswer.PreconditionFailed(), new GoogleEventAnswer.Found(Event(link.TargetId, "\"etag-2\"", own: true)), new GoogleEventAnswer.PreconditionFailed());

        // Act
        var outcome = await Action(events).ApplyAsync(Request(Mirror(), link), new CountingContext(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new ApplyOutcome.Failed("google.412"), outcome);
        Assert.Equal(["update", "get", "update"], events.Calls.Select(call => call.Operation));
    }

    // Every id from generation 0 on exists cancelled: the apply gives up after MaximumGenerationsTried inserts.
    [Fact]
    public async Task Apply_EveryGenerationExistsCancelled_FailsTheItemAfterTheLastGenerationTried()
    {
        // Arrange
        var events = new ScriptedGoogleEvents();
        for (var generation = 0; generation < MaximumGenerationsTried; generation++)
        {
            var id = MirrorEventId.For(FlowId, SourceKey, generation);
            events.Answer(new GoogleEventAnswer.AlreadyExists(), new GoogleEventAnswer.Found(new GoogleEvent(id, null, GoogleEventStatus.Cancelled, null, null, null, FrozenDictionary<string, string>.Empty)));
        }

        // Act
        var outcome = await Action(events).ApplyAsync(Request(Mirror(), link: null), new CountingContext(), TestContext.Current.CancellationToken);

        // Assert: no update of any cancelled event.
        Assert.Equal(new ApplyOutcome.Failed("google.generationsExhausted"), outcome);
        Assert.Equal(MaximumGenerationsTried, events.Calls.Count(call => call.Operation == "insert"));
        Assert.DoesNotContain(events.Calls, call => call.Operation == "update");
    }

    [Fact]
    public async Task Apply_LinkWithoutAnEtag_ReadsTheEventFirstAndUpdatesWithItsEtag()
    {
        // Arrange
        var link = Link(generation: 0) with { Etag = null };
        var events = new ScriptedGoogleEvents();
        events.Answer(new GoogleEventAnswer.Found(Event(link.TargetId, "\"etag-read\"", own: true)), Written(0));

        // Act
        var outcome = await Action(events).ApplyAsync(Request(Mirror(), link), new CountingContext(), TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<ApplyOutcome.Updated>(outcome);
        Assert.Equal([("get", (string?)null), ("update", "\"etag-read\"")], events.Calls.Select(call => (call.Operation, call.Etag)));
    }

    // The target check writes over, writes again or deletes only what it proves to be this flow's mirror (REQ-036,
    // S-048): every correction built around an event that is not sends nothing and fails with google.notOwnMirror.
    [Theory]
    [InlineData("overwrite: the listed id is another than the link's")]
    [InlineData("overwrite: the listed source tag is another source event's")]
    [InlineData("overwrite: the listed event is cancelled")]
    [InlineData("overwrite: the listed event is not tagged as a mirror")]
    [InlineData("overwrite: the link's id is another flow's")]
    [InlineData("recreate: the link's id is another source event's")]
    [InlineData("remove: an id Google gave")]
    [InlineData("remove: a cancelled event")]
    [InlineData("remove: the stop marker")]
    [InlineData("remove: an event of unknown tags")]
    public async Task Check_CorrectionOfAnEventNotProvenThisFlowsOwn_SendsNothingAndFailsTheItem(string which)
    {
        // Arrange
        var ownId = MirrorEventId.For(FlowId, SourceKey, 0);
        var ownHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(SourceKey)));
        var listed = new TargetEvent(ownId, "\"etag-2\"", IsCancelled: false, TargetEventKind.Mirror, ownHash, NextWeek);
        var link = Link(generation: 0);
        var (correction, target, entry) = which switch
        {
            "overwrite: the listed id is another than the link's" => (TargetCorrection.Overwrite, listed with { Id = MirrorEventId.For(FlowId, SourceKey, 1) }, link),
            "overwrite: the listed source tag is another source event's" => (TargetCorrection.Overwrite, listed with { SourceKeyHash = new string('0', 64) }, link),
            "overwrite: the listed event is cancelled" => (TargetCorrection.Overwrite, listed with { IsCancelled = true }, link),
            "overwrite: the listed event is not tagged as a mirror" => (TargetCorrection.Overwrite, listed with { Kind = TargetEventKind.Unknown, SourceKeyHash = null }, link),
            "overwrite: the link's id is another flow's" => (TargetCorrection.Overwrite, listed, link with { TargetId = MirrorEventId.For(new Guid("00000000-0000-0000-0000-000000000099"), SourceKey, 0) }),
            "recreate: the link's id is another source event's" => (TargetCorrection.Recreate, listed with { IsCancelled = true }, link with { TargetId = MirrorEventId.For(FlowId, SourceKey + "-other", 0) }),
            "remove: an id Google gave" => (TargetCorrection.RemoveOrphan, listed with { Id = "handmade00001" }, (LinkEntry?)null),
            "remove: a cancelled event" => (TargetCorrection.RemoveOrphan, listed with { IsCancelled = true }, null),
            "remove: the stop marker" => (TargetCorrection.RemoveOrphan, listed with { Kind = TargetEventKind.Marker }, null),
            _ => (TargetCorrection.RemoveOrphan, listed with { Kind = TargetEventKind.Unknown, SourceKeyHash = null }, null),
        };
        var removal = correction == TargetCorrection.RemoveOrphan;
        var request = Request(Mirror(), entry);
        var check = new CheckRequest(request.ConnectionId, request.Settings, FlowId, correction, target, removal ? null : SourceKey, removal ? null : Mirror(), entry);
        var events = new ScriptedGoogleEvents { Always = new GoogleEventAnswer.Deleted() };

        // Act
        var outcome = await Action(events, new ScriptedCalendars()).CheckAsync(check, new CountingContext(), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("google.notOwnMirror", Assert.IsType<ApplyOutcome.Failed>(outcome).ErrorCode);
        Assert.Empty(events.Calls);
    }

    private static ApplyRequest Request(MirrorEvent? mirror, LinkEntry? link)
    {
        using var settings = JsonDocument.Parse("""{"calendarId":"synthetic-calendar-1","calendarName":"Clients","reminders":"none","markerEnabled":true,"markerDelayMinutes":30}""");
        return new ApplyRequest(ConnectionId, settings.RootElement.Clone(), FlowId, SourceKey, mirror, link);
    }

    private static MirrorEvent Mirror() => new()
    {
        Title = "Contoso review",
        Start = MirrorTime.At(NextWeek),
        End = MirrorTime.At(NextWeek.AddHours(1)),
        Transparency = Transparency.Opaque,
        Visibility = Visibility.Default,
        Location = "Contoso office",
        Description = "Organizer: Robin Sample",
        SourceUrl = "https://outlook.office365.com/calendar/item/synthetic-source-1",
        Reminders = ReminderMode.None,
        ResponseState = ResponseStatus.Accepted,
        Mark = MirrorMark.None,
        ContentHash = "synthetic-hash-1",
    };

    private static LinkEntry Link(int generation) => new()
    {
        TargetId = MirrorEventId.For(FlowId, SourceKey, generation),
        Generation = generation,
        ContentHash = "synthetic-hash-0",
        Etag = "\"etag-1\"",
        StartUtc = NextWeek,
        EndUtc = NextWeek.AddHours(1),
    };

    private static GoogleEventAnswer.Written Written(int generation) => new(Event(MirrorEventId.For(FlowId, SourceKey, generation), "\"etag-written\"", own: true));

    private static GoogleEvent Event(string id, string? etag, bool own) => new(
        id,
        etag,
        GoogleEventStatus.Confirmed,
        NextWeek,
        GoogleEventTime.At(NextWeek),
        GoogleEventTime.At(NextWeek.AddHours(1)),
        own ? MirrorTags.ForMirror(FlowId, SourceKey) : FrozenDictionary<string, string>.Empty);

    // A clock that moves a second each time the pacer looks at it, so that no test waits for a pacer slot in real time.
    private sealed class SecondPerLook : TimeProvider
    {
        private long _seconds;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Increment(ref _seconds) * TimeSpan.TicksPerSecond;
    }

    private sealed class CreatedAccess : IGoogleCalendarAccessSource
    {
        public Task<CalendarAccess?> FindCalendarAccessAsync(Guid connectionId, CancellationToken cancellationToken) => Task.FromResult<CalendarAccess?>(CalendarAccess.Created);
    }

    // Answers the reads scripted first, in order, and then Answer; it records every read and the token it carried.
    private sealed class ScriptedCalendars : IGoogleCalendarListClient
    {
        private readonly Queue<GoogleCalendarAnswer> _first = new();

        public GoogleCalendarAnswer Answer { get; init; } = new GoogleCalendarAnswer.NotFound();

        public List<(string CalendarId, CalendarAccess Access)> Reads { get; } = [];

        public List<string> Tokens { get; } = [];

        public void First(params GoogleCalendarAnswer[] answers)
        {
            foreach (var answer in answers)
            {
                _first.Enqueue(answer);
            }
        }

        public Task<GoogleCalendarAnswer> ListOwnedCalendarsAsync(string accessToken, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The action lists no calendars.");

        public Task<GoogleCalendarAnswer> CreateCalendarAsync(string accessToken, string name, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The action creates no calendar.");

        public Task<GoogleCalendarAnswer> GetCalendarAsync(string accessToken, string calendarId, CalendarAccess calendarAccess, CancellationToken cancellationToken)
        {
            Reads.Add((calendarId, calendarAccess));
            Tokens.Add(accessToken);
            if (Reads.Count > 10_000)
            {
                throw new InvalidOperationException("The action read the calendar again without end.");
            }

            return Task.FromResult(_first.TryDequeue(out var first) ? first : Answer);
        }
    }

    // The run's budget of 5 minutes, spent without waiting; one token, and a fresh one when asked.
    private sealed class CountingContext : INodeRunContext
    {
        private TimeSpan _budgetLeft = TimeSpan.FromMinutes(5);

        public AccessTokenResult Token { get; init; } = new AccessTokenResult.Issued("synthetic-access-token", DateTimeOffset.MaxValue);

        public List<TimeSpan> Waits { get; } = [];

        public Guid FlowId => GoogleMirrorScriptedTests.FlowId;

        public IAccessTokenSource Tokens => new TokenSource(Token);

        public TimeProvider Time { get; } = TimeProvider.System;

        public Task<bool> WaitForThrottleAsync(TimeSpan wait, CancellationToken cancellationToken)
        {
            if (wait > _budgetLeft)
            {
                return Task.FromResult(false);
            }

            _budgetLeft -= wait;
            Waits.Add(wait);
            return Task.FromResult(true);
        }

        public Task<bool> HasActiveLinkAsync(string sourceKey, CancellationToken cancellationToken) => Task.FromResult(false);

        public Task<IReadOnlyList<string>> ActiveSourceKeysOfSeriesAsync(string seriesId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public void ReportRead(int count)
        {
        }

        private sealed class TokenSource(AccessTokenResult token) : IAccessTokenSource
        {
            public Task<AccessTokenResult> GetAccessTokenAsync(Guid connectionId, CancellationToken cancellationToken) => Task.FromResult(token);

            public Task<AccessTokenResult> GetFreshAccessTokenAsync(Guid connectionId, string refusedAccessToken, CancellationToken cancellationToken) =>
                Task.FromResult<AccessTokenResult>(new AccessTokenResult.Issued("synthetic-fresh-token", DateTimeOffset.MaxValue));
        }
    }
}

// An events client that answers from a script, in order, and then with Always; it records every call.
internal sealed class ScriptedGoogleEvents : IGoogleCalendarEventsClient
{
    private readonly Queue<GoogleEventAnswer> _answers = new();

    public GoogleEventAnswer? Always { get; init; }

    public List<(string Operation, string AccessToken, string? EventId, string? Etag)> Calls { get; } = [];

    public void Answer(params GoogleEventAnswer[] answers)
    {
        foreach (var answer in answers)
        {
            _answers.Enqueue(answer);
        }
    }

    public Task<GoogleEventAnswer> InsertAsync(string accessToken, string calendarId, GoogleEventBody body, CancellationToken cancellationToken) =>
        Next("insert", accessToken, body.Id, null);

    public Task<GoogleEventAnswer> GetAsync(string accessToken, string calendarId, string eventId, CancellationToken cancellationToken) =>
        Next("get", accessToken, eventId, null);

    public Task<GoogleEventAnswer> UpdateAsync(string accessToken, string calendarId, string eventId, GoogleEventBody body, string etag, CancellationToken cancellationToken) =>
        Next("update", accessToken, eventId, etag);

    public Task<GoogleEventAnswer> DeleteAsync(string accessToken, string calendarId, string eventId, CancellationToken cancellationToken) =>
        Next("delete", accessToken, eventId, null);

    public Task<GoogleEventAnswer> ListTaggedAsync(string accessToken, string calendarId, string privateProperty, DateTime timeMinUtc, DateTime timeMaxUtc, string? pageToken, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The action lists nothing.");

    private Task<GoogleEventAnswer> Next(string operation, string accessToken, string? eventId, string? etag)
    {
        Calls.Add((operation, accessToken, eventId, etag));
        if (Calls.Count > 10_000)
        {
            throw new InvalidOperationException("The action asked again without end.");
        }

        return Task.FromResult(_answers.TryDequeue(out var answer) ? answer : Always ?? throw new InvalidOperationException($"No answer is scripted for call {Calls.Count}."));
    }
}

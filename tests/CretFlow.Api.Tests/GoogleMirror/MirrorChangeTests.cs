using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using CretFlow.Api.Tests.Runs;
using CretFlow.Connectors.Google.Events;

namespace CretFlow.Api.Tests.GoogleMirror;

// The first mirror from end to end: the Microsoft 365 trigger, the shape and the Google mirror action against both
// fakes, for new, changed, cancelled and deleted events (REQ-021 to REQ-024), series (REQ-020), events filtered out
// (REQ-030, REQ-031), the owner's own events (REQ-036) and the reminders setting.
public sealed class MirrorChangeTests
{
    private static readonly DateTime NextWeek = MirrorWorld.NextWeek;

    // REQ-021, first scenario, the fake half.
    [Fact]
    public async Task Run_NewInvitationForNextWeek_GoogleShowsItAtTheSameTimeWithTheUnansweredMark()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.RunExpectingAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1), new FakeEventDetails { Response = "notResponded" });

        // Act
        await world.RunExpectingAsync();

        // Assert
        var mirror = Assert.Single(world.Visible);
        Assert.Equal("[?] Contoso review", mirror.Title);
        Assert.Equal((NextWeek, NextWeek.AddHours(1)), (mirror.Start!.DateTimeUtc!.Value, mirror.End!.DateTimeUtc!.Value));
        Assert.Equal(MirrorEventId.For(world.FlowId, id, 0), mirror.Id);
        Assert.Equal(MirrorTags.ForMirror(world.FlowId, id).OrderBy(tag => tag.Key), mirror.Tags.OrderBy(tag => tag.Key));
        Assert.Equal("default", mirror.EventType);
        var link = await world.LinkAsync(id);
        Assert.Equal((mirror.Id, 0, mirror.ETag), (link.TargetId, link.Generation, link.Etag));
    }

    // REQ-022, first scenario.
    [Fact]
    public async Task Run_MeetingMovedFrom10To11_MovesTheSameMirrorOnGoogle()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var before = Assert.Single(world.Visible);
        world.Graph.Move(id, NextWeek.AddHours(1));

        // Act
        var run = await world.RunExpectingAsync();

        // Assert
        var after = Assert.Single(world.Visible);
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(NextWeek.AddHours(1), after.Start!.DateTimeUtc);
        Assert.Equal(RunItemAction.Updated, Assert.Single(await world.ItemsAsync(run)).Action);
    }

    // REQ-022, second scenario.
    [Fact]
    public async Task Run_UnansweredInvitationAccepted_TheMirrorLosesItsMark()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1), new FakeEventDetails { Response = "notResponded" });
        await world.RunExpectingAsync();
        Assert.Equal("[?] Contoso review", Assert.Single(world.Visible).Title);
        world.Graph.Change(id, details => details with { Response = "accepted" });

        // Act
        await world.RunExpectingAsync();

        // Assert
        Assert.Equal("Contoso review", Assert.Single(world.Visible).Title);
    }

    // REQ-022, third scenario: a change the mapping drops (a category, say) is read, and writes nothing.
    [Fact]
    public async Task Run_ChangeThatNoMirroredFieldShows_ReadsTheEventAndSendsNothingToGoogle()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        world.Graph.Change(id, details => details with { Response = "accepted" });

        // Act
        Run? run = null;
        var requests = await world.GoogleRequestsDuringAsync(async () => run = await world.RunExpectingAsync());

        // Assert
        Assert.Empty(requests);
        Assert.Equal(1, run!.Counts.Read);
        Assert.Empty(await world.ItemsAsync(run));
    }

    // REQ-023, first and second scenarios.
    [Fact]
    public async Task Run_MeetingCancelledAndOwnAppointmentDeleted_BothMirrorsAreGoneFromGoogle()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var meeting = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        var appointment = world.Graph.Add("Fabrikam preparation", NextWeek.AddDays(1), TimeSpan.FromHours(1), new FakeEventDetails { IsOrganizer = true, Response = "organizer" });
        await world.RunExpectingAsync();
        Assert.Equal(2, world.Visible.Count);
        world.Graph.Cancel(meeting);
        world.Graph.Delete(appointment);

        // Act
        var run = await world.RunExpectingAsync();

        // Assert
        Assert.Empty(world.Visible);
        Assert.True(world.MirrorOf(meeting)!.IsCancelled);
        Assert.True(world.MirrorOf(appointment)!.IsCancelled);
        Assert.Empty(await world.World.LinksAsync(world.FlowId));
        Assert.All(await world.ItemsAsync(run), item => Assert.Equal(RunItemAction.Removed, item.Action));
    }

    // REQ-020, first and second scenarios, with the guard passing everything until S-025.
    [Fact]
    public async Task Run_WeeklySeriesWithAMovedAndACancelledOccurrenceThenThisAndFollowing_OneSingleEventPerRemainingOccurrence()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var series = world.Graph.AddSeries("Fabrikam weekly", NextWeek, TimeSpan.FromHours(1), count: 10);
        var moved = FakeGraphCalendar.OccurrenceId(series, 2);
        var cancelled = FakeGraphCalendar.OccurrenceId(series, 3);
        world.Graph.Move(moved, NextWeek.AddDays(14).AddHours(3));
        world.Graph.Cancel(cancelled);

        // Act: the first run, then "this and following" from the seventh occurrence.
        await world.RunExpectingAsync();
        var afterFirst = world.Visible;
        var newSeries = world.Graph.SplitSeries(FakeGraphCalendar.OccurrenceId(series, 6), details => details with { Subject = "Fabrikam weekly, new format" });
        await world.RunExpectingAsync();

        // Assert: nine single events, the moved one at its new time, none for the cancelled one.
        Assert.Equal(9, afterFirst.Count);
        Assert.All(afterFirst, mirror => Assert.DoesNotContain("recurrence", mirror.Json, StringComparison.Ordinal));
        Assert.Equal(NextWeek.AddDays(14).AddHours(3), afterFirst.Single(mirror => mirror.Id == MirrorEventId.For(world.FlowId, moved, 0)).Start!.DateTimeUtc);
        Assert.DoesNotContain(afterFirst, mirror => mirror.Id == MirrorEventId.For(world.FlowId, cancelled, 0));

        // The old occurrences from the split are replaced by the new series' ones.
        var visible = world.Visible;
        var oldKept = world.Graph.OccurrenceIds(series, MirrorWorld.Today, MirrorWorld.Today.AddDays(120)).Where(key => key != cancelled);
        var created = world.Graph.OccurrenceIds(newSeries, MirrorWorld.Today, MirrorWorld.Today.AddDays(120));
        Assert.Equal(4, created.Count);
        Assert.Equal(
            oldKept.Concat(created).Select(key => MirrorEventId.For(world.FlowId, key, 0)).Order(StringComparer.Ordinal),
            visible.Select(mirror => mirror.Id).Order(StringComparer.Ordinal));
        Assert.Equal(4, visible.Count(mirror => mirror.Title == "Fabrikam weekly, new format"));
        Assert.All(Enumerable.Range(6, 4), index => Assert.True(world.MirrorOf(FakeGraphCalendar.OccurrenceId(series, index))!.IsCancelled));
    }

    // REQ-024, first scenario, the mirror half.
    [Fact]
    public async Task Run_MeetingMoved200DaysAhead_TheMirrorIsAtTheNewDateAndWasNeverDeleted()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var newStart = NextWeek.AddDays(200);
        world.Graph.Move(id, newStart);

        // Act
        var requests = await world.GoogleRequestsDuringAsync(() => world.RunExpectingAsync());

        // Assert
        var mirror = Assert.Single(world.Visible);
        Assert.Equal(MirrorEventId.For(world.FlowId, id, 0), mirror.Id);
        Assert.Equal(newStart, mirror.Start!.DateTimeUtc);
        Assert.DoesNotContain(world.Google.Requests, request => request.Method == HttpMethod.Delete);
        Assert.Equal(["PUT"], MirrorWorld.Methods(requests));
    }

    // REQ-030, second scenario; REQ-031, fourth scenario, the removal half.
    [Fact]
    public async Task Run_MeetingDeclinedAndAppointmentMadePrivateUnderSkip_BothLoseTheirMirrors()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync(definition => FlowSeed.NodeSettings(definition, "shape")["privateAppointments"] = "skip");
        var meeting = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        var appointment = world.Graph.Add("Doctor", NextWeek.AddDays(1), TimeSpan.FromHours(1), new FakeEventDetails { IsOrganizer = true, Response = "organizer" });
        await world.RunExpectingAsync();
        Assert.Equal(2, world.Visible.Count);
        world.Graph.Decline(meeting);
        world.Graph.SetSensitivity(appointment, "private");

        // Act
        var run = await world.RunExpectingAsync();

        // Assert
        Assert.Empty(world.Visible);
        Assert.Empty(await world.World.LinksAsync(world.FlowId));
        Assert.Equal([RunItemAction.Removed, RunItemAction.Removed], (await world.ItemsAsync(run)).Select(item => item.Action));
    }

    // REQ-036, first scenario, the run half.
    [Fact]
    public async Task Run_TargetCalendarWithTheOwnersUntaggedEvents_ChangesNoneOfThem()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var own = new[]
        {
            world.Google.AddOwnEvent(MirrorWorld.CalendarId, "Dentist", GoogleEventTime.At(NextWeek), GoogleEventTime.At(NextWeek.AddHours(1))),
            world.Google.AddOwnEvent(MirrorWorld.CalendarId, "Holiday", GoogleEventTime.OnDate(DateOnly.FromDateTime(NextWeek.AddDays(2))), GoogleEventTime.OnDate(DateOnly.FromDateTime(NextWeek.AddDays(3)))),
        };
        var moved = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        var cancelled = world.Graph.Add("Fabrikam workshop", NextWeek.AddDays(2), TimeSpan.FromHours(2));
        await world.RunExpectingAsync();
        world.Graph.Move(moved, NextWeek.AddHours(2));
        world.Graph.Cancel(cancelled);
        world.Graph.Add("Northwind Traders call", NextWeek.AddDays(3), TimeSpan.FromHours(1));

        // Act
        await world.RunExpectingAsync();

        // Assert
        Assert.All(own, before => Assert.Equal(before.Json, world.Google.Event(MirrorWorld.CalendarId, before.Id)!.Json));
        Assert.DoesNotContain(world.Google.Requests, request => own.Any(handmade => request.Address.AbsolutePath.EndsWith("/" + handmade.Id, StringComparison.Ordinal)));
        Assert.Equal(4, world.Visible.Count);
    }

    // The reminders come from the action's own setting, never from the shape.
    [Theory]
    [InlineData("none", false, 0)]
    [InlineData("calendarDefault", true, 0)]
    public async Task Run_RemindersSetting_DecidesTheMirrorsReminders(string reminders, bool useDefault, int overrides)
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync(definition => FlowSeed.NodeSettings(definition, "target")["reminders"] = reminders);
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));

        // Act
        await world.RunExpectingAsync();

        // Assert
        var mirror = Assert.Single(world.Visible);
        Assert.Equal((useDefault, overrides), (mirror.RemindersUseDefault, mirror.ReminderOverrides));
    }

    // A change of the setting reaches an existing mirror only at that mirror's next change: the setting is not part of
    // the shape's content hash, and rewriting every mirror for it is not worth Google's quota.
    [Fact]
    public async Task Run_RemindersSettingChanged_ReachesAMirrorAtItsNextChangeOnly()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var changed = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        var unchanged = world.Graph.Add("Fabrikam workshop", NextWeek.AddDays(1), TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var definition = FlowSeed.Definition(world.SourceId, world.TargetId);
        FlowSeed.NodeSettings(definition, "target")["calendarId"] = MirrorWorld.CalendarId;
        FlowSeed.NodeSettings(definition, "target")["reminders"] = "calendarDefault";
        await world.World.ChangeFlowAsync(world.FlowId, _ => { }, (flows, flow) =>
            flows.AddVersion(flow.SaveDefinition(Api.Flows.FlowDefinition.FromJson(definition.ToJsonString()), RunWorld.Start.UtcDateTime)!));

        // Act
        var withoutChange = await world.GoogleRequestsDuringAsync(() => world.RunExpectingAsync());
        world.Graph.Rename(changed, "Contoso review, new agenda");
        await world.RunExpectingAsync();

        // Assert
        Assert.Empty(withoutChange);
        Assert.Equal(true, world.MirrorOf(changed)!.RemindersUseDefault);
        Assert.Equal(false, world.MirrorOf(unchanged)!.RemindersUseDefault);
    }
}

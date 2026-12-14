using System.Net;
using CretFlow.Api.Flows;
using CretFlow.Api.Flows.Shape;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using CretFlow.Api.Tests.Runs;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Google.Events;

namespace CretFlow.Api.Tests.GoogleMirror;

// The apply table against the fake Google calendar, end to end: the crash points 2 and 3 of the delivery semantics
// (REQ-038 to REQ-040), manual deletes and edits (REQ-037, REQ-040, REQ-041), throttling and pacing (REQ-045, REQ-046),
// the stops, and descriptions that read as markup.
public sealed class MirrorDeliveryTests
{
    private static readonly DateTime NextWeek = MirrorWorld.NextWeek;

    // REQ-040, first scenario: crash point 2.
    [Fact]
    public async Task Run_ProcessKilledAfterGoogleCreatedTheMirrorBeforeItsLinkWasSaved_TheReplayUpdatesItAndOneMirrorExists()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        var kill = ProcessKill.At(world.World, RunHook.AfterTargetWrite);
        await Assert.ThrowsAsync<ProcessKilledException>(() => world.RunAsync());
        Assert.Single(world.Visible);
        world.World.AtHook = null;
        world.World.RestartOn(kill.Copy!);
        Assert.Empty(await world.World.LinksAsync(world.FlowId));

        // Act
        Run? run = null;
        var requests = await world.GoogleRequestsDuringAsync(async () => run = await world.RunExpectingAsync());

        // Assert: the insert met the mirror (409), read it, found it CretFlow's own and updated it.
        Assert.Equal(["POST", "GET", "PUT"], MirrorWorld.Methods(MirrorWorld.WithoutLists(requests)));
        var mirror = Assert.Single(world.Visible);
        Assert.Equal(MirrorEventId.For(world.FlowId, id, 0), mirror.Id);
        Assert.Single(world.Google.Events(MirrorWorld.CalendarId));
        var link = await world.LinkAsync(id);
        Assert.Equal((mirror.Id, 0, mirror.ETag), (link.TargetId, link.Generation, link.Etag));
        Assert.Equal(RunItemAction.Created, Assert.Single(await world.ItemsAsync(run!)).Action);
    }

    // REQ-038, first scenario, and REQ-039, first scenario: crash point 3.
    [Fact]
    public async Task Run_ProcessKilledAfterFourOfTenLinksWereSaved_TheRestartAppliesTheOtherSixWritesNothingForTheFourAndStoresTheCursor()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.RunExpectingAsync();
        var cursorBefore = (await world.World.FlowAsync(world.FlowId)).CursorJson;
        var ids = Enumerable.Range(0, 10).Select(index => world.Graph.Add($"Contoso review {index}", NextWeek.AddDays(index), TimeSpan.FromHours(1))).ToList();
        var kill = ProcessKill.At(world.World, RunHook.AfterLinkSaved, occurrence: 4);
        await Assert.ThrowsAsync<ProcessKilledException>(() => world.RunAsync());
        world.World.AtHook = null;
        world.World.RestartOn(kill.Copy!);
        Assert.Equal(4, (await world.World.LinksAsync(world.FlowId)).Count);
        Assert.Equal(cursorBefore, (await world.World.FlowAsync(world.FlowId)).CursorJson);

        // Act
        var requests = await world.GoogleRequestsDuringAsync(() => world.RunExpectingAsync());

        // Assert: one insert for each of the six, no request for the four the replay carries unchanged.
        Assert.Equal(Enumerable.Repeat("POST", 6), MirrorWorld.Methods(requests));
        var linked = await world.World.LinksAsync(world.FlowId);
        Assert.Equal(ids.Order(StringComparer.Ordinal), linked.Select(link => link.SourceKey).Order(StringComparer.Ordinal));
        Assert.Equal(10, world.Visible.Count);
        Assert.NotEqual(cursorBefore, (await world.World.FlowAsync(world.FlowId)).CursorJson);
    }

    // REQ-040, second scenario; REQ-037, second scenario, the source-change half.
    [Fact]
    public async Task Run_MirrorDeletedByHandThenSourceChanged_RecreatesItWithGenerationOneAndAnotherId()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var first = Assert.Single(world.Visible);
        world.Google.DeleteByHand(first.Id);
        world.Graph.Rename(id, "Contoso review, new agenda");

        // Act
        Run? run = null;
        var requests = await world.GoogleRequestsDuringAsync(async () => run = await world.RunExpectingAsync());

        // Assert: the update met another etag, the read found the mirror cancelled, the next generation was inserted.
        Assert.Equal(["PUT", "GET", "POST"], MirrorWorld.Methods(requests));
        var mirror = Assert.Single(world.Visible);
        Assert.Equal(MirrorEventId.For(world.FlowId, id, 1), mirror.Id);
        Assert.NotEqual(first.Id, mirror.Id);
        Assert.Equal("Contoso review, new agenda", mirror.Title);
        var link = await world.LinkAsync(id);
        Assert.Equal((mirror.Id, 1, mirror.ETag), (link.TargetId, link.Generation, link.Etag));
        Assert.Equal(RunItemAction.Recreated, Assert.Single(await world.ItemsAsync(run!)).Action);
    }

    // A mirror Google dropped for good answers 404 to the update: the same recreation.
    [Fact]
    public async Task Run_MirrorPurgedThenSourceChanged_RecreatesItWithTheNextGeneration()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var first = Assert.Single(world.Visible);
        world.Google.DeleteByHand(first.Id);
        world.Google.Purge(first.Id);
        world.Graph.Rename(id, "Contoso review, new agenda");

        // Act
        var requests = await world.GoogleRequestsDuringAsync(() => world.RunExpectingAsync());

        // Assert
        Assert.Equal(["PUT", "POST"], MirrorWorld.Methods(requests));
        Assert.Equal(MirrorEventId.For(world.FlowId, id, 1), Assert.Single(world.Visible).Id);
    }

    // REQ-041, first scenario.
    [Fact]
    public async Task Run_MirrorEditedByHandThenSourceChanged_TheFirstUpdateMeetsAnotherEtagTheSecondShowsTheSourceData()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var first = Assert.Single(world.Visible);
        var edited = world.Google.EditByHand(first.Id, "Renamed by hand");
        world.Graph.Rename(id, "Contoso review, new agenda");

        // Act
        Run? run = null;
        var requests = await world.GoogleRequestsDuringAsync(async () => run = await world.RunExpectingAsync());

        // Assert
        Assert.Equal(["PUT", "GET", "PUT"], MirrorWorld.Methods(requests));
        Assert.Equal([first.ETag, edited.ETag], requests.Where(request => request.Method == HttpMethod.Put).Select(request => request.IfMatch));
        var mirror = Assert.Single(world.Visible);
        Assert.Equal((first.Id, "Contoso review, new agenda"), (mirror.Id, mirror.Title));
        Assert.Equal(mirror.ETag, (await world.LinkAsync(id)).Etag);
        Assert.Equal(RunItemAction.Updated, Assert.Single(await world.ItemsAsync(run!)).Action);
    }

    // A mirror created by a run that never saved its link, then deleted by hand: the replay's insert meets the cancelled
    // id and writes the next generation.
    [Fact]
    public async Task Run_InsertMeetsAMirrorDeletedByHand_InsertsTheNextGeneration()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        var kill = ProcessKill.At(world.World, RunHook.AfterTargetWrite);
        await Assert.ThrowsAsync<ProcessKilledException>(() => world.RunAsync());
        world.World.AtHook = null;
        world.World.RestartOn(kill.Copy!);
        world.Google.DeleteByHand(MirrorEventId.For(world.FlowId, id, 0));

        // Act
        var requests = await world.GoogleRequestsDuringAsync(() => world.RunExpectingAsync());

        // Assert
        Assert.Equal(["POST", "GET", "POST"], MirrorWorld.Methods(MirrorWorld.WithoutLists(requests)));
        Assert.Equal(MirrorEventId.For(world.FlowId, id, 1), Assert.Single(world.Visible).Id);
        Assert.Equal(1, (await world.LinkAsync(id)).Generation);
    }

    // An event on the target calendar with the id of generation 0 that is not this flow's own is left alone.
    [Fact]
    public async Task Run_InsertMeetsAnEventThatIsNotThisFlowsOwn_LeavesItAndInsertsTheNextGeneration()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        var foreign = world.Google.AddOwnEvent(
            MirrorWorld.CalendarId,
            "Another flow's mirror",
            GoogleEventTime.At(NextWeek),
            GoogleEventTime.At(NextWeek.AddHours(1)),
            MirrorTags.ForMirror(Guid.NewGuid(), id),
            MirrorEventId.For(world.FlowId, id, 0));

        // Act
        var requests = await world.GoogleRequestsDuringAsync(() => world.RunExpectingAsync());

        // Assert
        Assert.Equal(["POST", "GET", "POST"], MirrorWorld.Methods(MirrorWorld.WithoutLists(requests)));
        Assert.Equal(foreign.Json, world.Google.Event(MirrorWorld.CalendarId, foreign.Id)!.Json);
        Assert.Equal("Contoso review", world.MirrorOf(id, generation: 1)!.Title);
        Assert.Equal(1, (await world.LinkAsync(id)).Generation);
    }

    // REQ-045, second scenario.
    [Fact]
    public async Task Run_WriteAnsweredUserRateLimitExceeded_IsSentAgainAfterABackoffAndNotRecordedAsFailed()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        world.Google.FailNext(GoogleFault.UserRateLimitExceeded, HttpMethod.Post);

        // Act
        Run? run = null;
        var requests = await world.GoogleRequestsDuringAsync(async () => run = await world.RunExpectingAsync());

        // Assert
        Assert.Equal(["POST", "POST"], MirrorWorld.Methods(MirrorWorld.WithoutLists(requests)));
        var writes = world.Google.WriteTimes(MirrorWorld.CalendarId);
        Assert.True(writes[^1] - writes[^2] >= TimeSpan.FromSeconds(1));
        Assert.Single(world.Visible);
        Assert.Equal(0, run!.Counts.Failed);
        Assert.Empty(await world.World.RetryItemsAsync(world.FlowId));
        Assert.Equal(RunItemAction.Created, Assert.Single(await world.ItemsAsync(run)).Action);
    }

    // REQ-046, first scenario, the pacing half.
    [Fact]
    public async Task Run_FirstSyncOf400Events_NoMoreThanFiveWritesASecondReachGoogle()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        world.StepsWhileQuiet = false;
        for (var index = 0; index < 400; index++)
        {
            world.Graph.Add($"Contoso review {index}", NextWeek.AddHours(index * 6), TimeSpan.FromHours(1));
        }

        // Act
        await world.RunExpectingAsync();

        // Assert
        var writes = world.Google.WriteTimes(MirrorWorld.CalendarId);
        Assert.Equal(400, writes.Count);
        Assert.All(Enumerable.Range(GoogleWritePacer.WritesPerSecond, writes.Count - GoogleWritePacer.WritesPerSecond), index =>
            Assert.True(writes[index] - writes[index - GoogleWritePacer.WritesPerSecond] >= TimeSpan.FromSeconds(1), $"Write {index} came too early."));
        Assert.Equal(400, world.Visible.Count);
    }

    [Fact]
    public async Task Run_GoogleQuotaExceeded_PausesTheFlowForTheQuotaAndKeepsTheCursor()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.RunExpectingAsync();
        var cursor = (await world.World.FlowAsync(world.FlowId)).CursorJson;
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        world.Google.FailNext(GoogleFault.QuotaExceeded);

        // Act
        await world.RunExpectingAsync(RunOutcome.Paused);

        // Assert
        var flow = await world.World.FlowAsync(world.FlowId);
        Assert.Equal((FlowState.Paused, PauseReason.GoogleQuota, cursor), (flow.State, flow.PauseReason, flow.CursorJson));
        Assert.Empty(world.Visible);
    }

    [Fact]
    public async Task Run_TargetCalendarDeleted_PausesTheFlowForTheMissingCalendar()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        world.Google.Delete(MirrorWorld.CalendarId);

        // Act
        await world.RunExpectingAsync(RunOutcome.Paused);

        // Assert
        var flow = await world.World.FlowAsync(world.FlowId);
        Assert.Equal((FlowState.Paused, PauseReason.TargetCalendarMissing), (flow.State, flow.PauseReason));
    }

    // REQ-014, third scenario: a deleted target calendar answers 404 to every request, a delete's too. The delete's 404 is
    // not taken as "this mirror is gone": the calendar is read, the flow pauses, and no link is dropped.
    [Fact]
    public async Task Run_TargetCalendarDeletedThenSourceEventsDeleted_PausesTheFlowAndKeepsEveryLink()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var first = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        var second = world.Graph.Add("Fabrikam review", NextWeek.AddDays(1), TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var linksBefore = (await world.World.LinksAsync(world.FlowId)).Select(link => (link.SourceKey, link.TargetId, link.Generation, link.Etag)).Order().ToList();
        var cursor = (await world.World.FlowAsync(world.FlowId)).CursorJson;
        world.Google.Delete(MirrorWorld.CalendarId);
        world.Graph.Delete(first);
        world.Graph.Delete(second);

        // Act
        Run? run = null;
        var requests = await world.GoogleRequestsDuringAsync(async () => run = await world.RunExpectingAsync(RunOutcome.Paused));

        // Assert: one delete, the calendar read, and nothing more.
        Assert.Equal(["DELETE", "GET"], MirrorWorld.Methods(requests));
        var flow = await world.World.FlowAsync(world.FlowId);
        Assert.Equal((FlowState.Paused, PauseReason.TargetCalendarMissing, cursor), (flow.State, flow.PauseReason, flow.CursorJson));
        Assert.Equal(linksBefore, (await world.World.LinksAsync(world.FlowId)).Select(link => (link.SourceKey, link.TargetId, link.Generation, link.Etag)).Order().ToList());
        Assert.DoesNotContain(await world.ItemsAsync(run!), item => item.Action == RunItemAction.Removed);
    }

    // The same for a changed source event: the update's 404 leads to an insert, which answers 404 too, and the link stays.
    [Fact]
    public async Task Run_TargetCalendarDeletedThenSourceChanged_PausesTheFlowAndKeepsTheLink()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var before = await world.LinkAsync(id);
        world.Google.Delete(MirrorWorld.CalendarId);
        world.Graph.Rename(id, "Contoso review, new agenda");

        // Act
        var requests = await world.GoogleRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Paused));

        // Assert
        Assert.Equal(["PUT", "POST"], MirrorWorld.Methods(requests));
        Assert.Equal(PauseReason.TargetCalendarMissing, (await world.World.FlowAsync(world.FlowId)).PauseReason);
        var after = await world.LinkAsync(id);
        Assert.Equal((before.TargetId, before.Generation, before.Etag, before.ContentHash), (after.TargetId, after.Generation, after.Etag, after.ContentHash));
    }

    // Added from S-023's review: Google renders HTML in a description, the shape gives plain text.
    [Fact]
    public async Task Run_DescriptionOrganizerAndJoinTextThatReadAsTags_AreSentEscapedWithTheirLineBreaksAndTheHashIsTheShapes()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync(definition => FlowSeed.NodeSettings(definition, "shape")["detailLevel"] = "full");
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1), new FakeEventDetails
        {
            OrganizerName = "<b>Robin Sample</b>",
            OnlineMeetingJoinUrl = "<a href=\"https://phish.example\">Join</a>",
            BodyContentType = "html",
            BodyContent = "<p>&lt;a href=\"https://phish.example\"&gt;Join&lt;/a&gt;</p><p>Fabrikam &amp; Northwind Traders</p>",
        });

        // Act
        await world.RunExpectingAsync();

        // Assert: nothing the source wrote is markup on Google; the text reads as the source wrote it.
        var mirror = Assert.Single(world.Visible);
        var description = mirror.Description!;
        Assert.DoesNotContain('<', description);
        Assert.DoesNotContain('>', description);
        Assert.Contains("&lt;a href=\"https://phish.example\"&gt;Join&lt;/a&gt;\n", description, StringComparison.Ordinal);
        Assert.Contains("Organizer: &lt;b&gt;Robin Sample&lt;/b&gt;\n", description, StringComparison.Ordinal);
        Assert.Contains("Fabrikam &amp; Northwind Traders", description, StringComparison.Ordinal);
        var plain = WebUtility.HtmlDecode(description);
        Assert.StartsWith("<a href=\"https://phish.example\">Join</a>\nOrganizer: <b>Robin Sample</b>\n", plain, StringComparison.Ordinal);

        // The stored hash is the shape's over the plain text, not over what Google was sent.
        var shaped = new MirrorEvent
        {
            Title = mirror.Title!,
            Start = MirrorTime.At(mirror.Start!.DateTimeUtc!.Value),
            End = MirrorTime.At(mirror.End!.DateTimeUtc!.Value),
            Transparency = Transparency.Opaque,
            Visibility = Visibility.Default,
            Location = mirror.Location,
            Description = plain,
            SourceUrl = mirror.SourceUrl,
            Reminders = ReminderMode.None,
            RecordedTitle = mirror.Title,
            RecordedLocation = mirror.Location,
            ResponseState = ResponseStatus.Accepted,
            Mark = MirrorMark.None,
            ContentHash = "",
        };
        Assert.Equal(MirrorContentHash.Compute(shaped), (await world.LinkAsync(id)).ContentHash);
    }
}

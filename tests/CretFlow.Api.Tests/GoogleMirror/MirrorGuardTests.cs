using System.Net;
using System.Text.Json;
using CretFlow.Api.Attention;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Runs;
using CretFlow.Connectors.Google.Events;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.GoogleMirror;

// The mass-deletion guard and the source-side reconcile over the whole mirror chain (REQ-028, REQ-027, REQ-025's crash):
// the real Microsoft 365 trigger against the fake Graph, the real shape and the real Google action against the fake
// Google calendar. A scheduled re-baseline is reached by moving the clock past the flow's next re-baseline.
public sealed class MirrorGuardTests
{
    private static readonly DateTime Today = MirrorWorld.Today;

    // REQ-028, first scenario.
    [Fact]
    public async Task Rebaseline_SnapshotLacks30Of100Links_HoldsEverythingPausesTheFlowAndRaisesOneItemGroupedBySeries()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        var (singles, series, occurrences) = Seed100(world);
        await world.RunExpectingAsync();
        await NextRebaselineAsync(world);
        var cursorBefore = (await world.World.FlowAsync(world.FlowId)).CursorJson;
        foreach (var id in singles.Take(10))
        {
            world.Graph.Delete(id);
        }

        world.Graph.Delete(series);
        world.Graph.Add("Fabrikam kick-off", Today.AddDays(9).AddHours(8), TimeSpan.FromHours(1));

        // Act
        Run? run = null;
        var requests = await world.GoogleRequestsDuringAsync(async () => run = await world.RunExpectingAsync(RunOutcome.Held));

        // Assert: nothing removed or created, the cursor kept, the flow waiting for the owner.
        Assert.Empty(requests);
        Assert.Equal(100, world.Visible.Count);
        Assert.Equal((RunReason.Rebaseline, RunNotes.RemovalsHeld), (run!.Reason, run.Note));
        var flow = await world.World.FlowAsync(world.FlowId);
        Assert.Equal((FlowState.Paused, PauseReason.RemovalsHeld, cursorBefore), (flow.State, flow.PauseReason, flow.CursorJson));
        var links = await world.World.LinksAsync(world.FlowId);
        Assert.Equal(100, links.Count(link => link.State == LinkState.Active));
        string[] missing = [.. singles.Take(10), .. occurrences];
        Assert.Equal(missing.Order(StringComparer.Ordinal), links.Where(link => link.HeldForRemovalAt is not null).Select(link => link.SourceKey).Order(StringComparer.Ordinal));
        Assert.Empty(await world.World.ItemsAsync(run.Id));

        var item = Assert.Single(await AttentionItemsAsync(browser));
        Assert.Equal(AttentionKinds.FlowRemovalsHeld, item.GetProperty("kind").GetString());
        Assert.Equal(("flow", world.FlowId), (item.GetProperty("subject").GetProperty("kind").GetString(), item.GetProperty("subject").GetProperty("id").GetGuid()));
        Assert.Equal((30, 25), (item.GetProperty("details").GetProperty("count").GetInt32(), item.GetProperty("details").GetProperty("threshold").GetInt32()));
        Assert.Equal(["removeHeld", "keepHeld"], item.GetProperty("actions").EnumerateArray().Select(action => action.GetProperty("kind").GetString()));
        var groups = item.GetProperty("heldRemovals").EnumerateArray().ToList();
        Assert.Equal(2, groups.Count);
        Assert.Equal(series, groups[0].GetProperty("seriesId").GetString());
        Assert.Equal(20, groups[0].GetProperty("events").GetArrayLength());
        Assert.All(groups[0].GetProperty("events").EnumerateArray(), held => Assert.Equal("Contoso daily", held.GetProperty("title").GetString()));
        Assert.Equal(JsonValueKind.Null, groups[1].GetProperty("seriesId").ValueKind);
        Assert.Equal(10, groups[1].GetProperty("events").GetArrayLength());
        var starts = groups[1].GetProperty("events").EnumerateArray().Select(held => held.GetProperty("startUtc").GetDateTime()).ToList();
        Assert.Equal(starts.Order(), starts);
    }

    // REQ-028, second scenario.
    [Fact]
    public async Task Rebaseline_SnapshotLacks15Of100Links_ConfirmsEachWithAReadAndRemovesTheirMirrors()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        var (singles, _, _) = Seed100(world);
        await world.RunExpectingAsync();
        await NextRebaselineAsync(world);
        var deleted = singles.Take(15).ToList();
        foreach (var id in deleted)
        {
            world.Graph.Delete(id);
        }

        // Act
        Run? run = null;
        var reads = await GraphReadsByIdDuringAsync(world, async () => run = await world.RunExpectingAsync());

        // Assert
        Assert.Equal(deleted.Order(StringComparer.Ordinal), reads.Order(StringComparer.Ordinal));
        Assert.Equal(85, world.Visible.Count);
        Assert.All(deleted, id => Assert.Null(world.MirrorOf(id) is { IsCancelled: false } mirror ? mirror : null));
        Assert.Equal(FlowState.Active, (await world.World.FlowAsync(world.FlowId)).State);
        Assert.Equal(15, (await world.ItemsAsync(run!)).Count(item => item.Action == RunItemAction.Removed));
        Assert.Empty(await AttentionItemsAsync(browser));
    }

    // REQ-028, third scenario.
    [Fact]
    public async Task Run_SeriesOf40DeletedByTheOrganizer_AppliesNothingOfTheBatchAndPausesTheFlowWithOneItem()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        var series = world.Graph.AddSeries("Contoso daily", Today.AddDays(2).AddHours(9), TimeSpan.FromMinutes(30), count: 40, interval: TimeSpan.FromDays(1));
        world.Graph.Add("Fabrikam review", Today.AddDays(3).AddHours(14), TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        Assert.Equal(41, world.Visible.Count);
        var cursorBefore = (await world.World.FlowAsync(world.FlowId)).CursorJson;
        world.Graph.Delete(series);
        world.Graph.Add("Northwind Traders call", Today.AddDays(5).AddHours(10), TimeSpan.FromHours(1));

        // Act
        Run? run = null;
        var requests = await world.GoogleRequestsDuringAsync(async () => run = await world.RunExpectingAsync(RunOutcome.Held));

        // Assert
        Assert.Equal(RunReason.Schedule, run!.Reason);
        Assert.Empty(requests);
        Assert.Equal(41, world.Visible.Count);
        var flow = await world.World.FlowAsync(world.FlowId);
        Assert.Equal((FlowState.Paused, PauseReason.RemovalsHeld, cursorBefore), (flow.State, flow.PauseReason, flow.CursorJson));
        var item = Assert.Single(await AttentionItemsAsync(browser));
        Assert.Equal((40, 20), (item.GetProperty("details").GetProperty("count").GetInt32(), item.GetProperty("details").GetProperty("threshold").GetInt32()));
        var group = Assert.Single(item.GetProperty("heldRemovals").EnumerateArray());
        Assert.Equal((series, 40), (group.GetProperty("seriesId").GetString(), group.GetProperty("events").GetArrayLength()));
    }

    // REQ-028, fourth scenario.
    [Fact]
    public async Task Rebaseline_EverySourceIdChanged_CreatesAndRemovesNoMirrorAndPausesTheFlow()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var ids = Enumerable.Range(0, 100).Select(index => world.Graph.Add($"Contoso review {index}", Start(index), TimeSpan.FromHours(1))).ToList();
        await world.RunExpectingAsync();
        await NextRebaselineAsync(world);
        for (var index = 0; index < 100; index++)
        {
            world.Graph.Delete(ids[index]);
            world.Graph.Add($"Contoso review {index}", Start(index), TimeSpan.FromHours(1));
        }

        // Act
        var requests = await world.GoogleRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Held));

        // Assert
        Assert.Empty(requests);
        Assert.Equal(100, world.Visible.Count);
        Assert.Equal((FlowState.Paused, PauseReason.RemovalsHeld), ((await world.World.FlowAsync(world.FlowId)).State, (await world.World.FlowAsync(world.FlowId)).PauseReason));
        Assert.Equal(100, (await world.World.LinksAsync(world.FlowId)).Count(link => link.HeldForRemovalAt is not null));
    }

    // REQ-028, fifth scenario.
    [Fact]
    public async Task RemoveThem_NextRunAppliesTheHeldBatchRemovingOnlyConfirmedDeletionsAndTheRunAfterItIsGuardedAgain()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        var (singles, _, _) = Seed100(world);
        await world.RunExpectingAsync();
        await NextRebaselineAsync(world);
        var deleted = singles.Take(29).ToList();
        foreach (var id in deleted)
        {
            world.Graph.Delete(id);
        }

        var moved = singles[29];
        world.Graph.Move(moved, Today.AddDays(200).AddHours(9));
        await world.RunExpectingAsync(RunOutcome.Held);

        // Act
        var postedAt = world.World.Clock.GetUtcNow().UtcDateTime;
        var status = await HeldRemovalsApi.AnswerAsync(browser, world.FlowId, "remove");
        var resumed = await world.World.FlowAsync(world.FlowId);
        Run? waived = null;
        var reads = await GraphReadsByIdDuringAsync(world, async () => waived = await world.RunExpectingAsync());

        // Assert: the owner's choice resumed the flow at once and resolved the item.
        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Equal((FlowState.Active, true, (DateTime?)postedAt), (resumed.State, resumed.GuardWaivedForNextRun, resumed.NextDueAt));
        Assert.Empty(await AttentionItemsAsync(browser));

        // The waived run confirmed every missing link with a read and removed only the confirmed deletions.
        Assert.Equal(RunReason.Rebaseline, waived!.Reason);
        Assert.Equal(deleted.Append(moved).Order(StringComparer.Ordinal), reads.Order(StringComparer.Ordinal));
        Assert.Equal(71, world.Visible.Count);
        Assert.Equal(Today.AddDays(200).AddHours(9), world.MirrorOf(moved)!.Start!.DateTimeUtc);
        var items = await world.ItemsAsync(waived);
        Assert.Equal(29, items.Count(item => item.Action == RunItemAction.Removed));
        Assert.Equal(RunItemAction.Updated, Assert.Single(items, item => item.Action != RunItemAction.Removed).Action);
        var flow = await world.World.FlowAsync(world.FlowId);
        Assert.False(flow.GuardWaivedForNextRun);
        Assert.DoesNotContain(await world.World.LinksAsync(world.FlowId), link => link.HeldForRemovalAt is not null);

        // The run after it evaluates the guard again.
        foreach (var id in singles.Skip(30).Take(30))
        {
            world.Graph.Delete(id);
        }

        await world.RunExpectingAsync(RunOutcome.Held);
        Assert.Equal(PauseReason.RemovalsHeld, (await world.World.FlowAsync(world.FlowId)).PauseReason);
    }

    // REQ-028, sixth scenario.
    [Fact]
    public async Task KeepThem_TheMirrorsStayTheirLinksAreRetiredAndTheFlowResumes()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        var (singles, _, _) = Seed100(world);
        await world.RunExpectingAsync();
        await NextRebaselineAsync(world);
        var deleted = singles.Take(30).ToList();
        foreach (var id in deleted)
        {
            world.Graph.Delete(id);
        }

        await world.RunExpectingAsync(RunOutcome.Held);

        // Act
        var postedAt = world.World.Clock.GetUtcNow().UtcDateTime;
        var status = await HeldRemovalsApi.AnswerAsync(browser, world.FlowId, "keep");
        var resumed = await world.World.FlowAsync(world.FlowId);
        var openAfterKeep = await AttentionItemsAsync(browser);
        var requests = await world.GoogleRequestsDuringAsync(() => world.RunExpectingAsync());

        // Assert: the owner's choice resumed the flow at once and resolved the item, before any run.
        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Equal((FlowState.Active, false, (DateTime?)postedAt), (resumed.State, resumed.GuardWaivedForNextRun, resumed.NextDueAt));
        Assert.Empty(openAfterKeep);
        Assert.Empty(MirrorWorld.WithoutLists(requests));
        Assert.Equal(100, world.Visible.Count);
        var links = await world.World.LinksAsync(world.FlowId);
        Assert.Equal(deleted.Order(StringComparer.Ordinal), links.Where(link => link.State == LinkState.Retired).Select(link => link.SourceKey).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(links, link => link.HeldForRemovalAt is not null);
        var flow = await world.World.FlowAsync(world.FlowId);
        Assert.Equal((FlowState.Active, (PauseReason?)null), (flow.State, flow.PauseReason));
        Assert.Empty(await AttentionItemsAsync(browser));
        Assert.Single(await AttentionItemsAsync(browser, "resolved"));
    }

    // S-055: an answer covers the held removals that were shown, and nothing else. The list showed 30; the flow was
    // disabled and enabled without a decision, and a run then held 35. The request names the 30 that were shown, so it
    // is refused: nothing is sent to Google, nothing changes, and the item stays open for a decision on the 35.
    [Theory]
    [InlineData("remove")]
    [InlineData("keep")]
    public async Task HeldRemovals_AnsweredWithASetThatDiffersFromTheStoredMarks_AnswerConflictSendNothingToGoogleAndLeaveTheItemOpen(string choice)
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        var (singles, _, _) = Seed100(world);
        await world.RunExpectingAsync();
        await NextRebaselineAsync(world);
        foreach (var id in singles.Take(30))
        {
            world.Graph.Delete(id);
        }

        await world.RunExpectingAsync(RunOutcome.Held);
        var shown = await HeldRemovalsApi.ShownAsync(browser, world.FlowId);
        await world.ChangeFlowAsync(flow => flow.Disable());
        await world.ChangeFlowAsync(flow => flow.Enable(world.World.Clock.GetUtcNow().UtcDateTime));
        foreach (var id in singles.Skip(30).Take(5))
        {
            world.Graph.Delete(id);
        }

        await world.RunExpectingAsync(RunOutcome.Held);
        var before = await world.World.FlowAsync(world.FlowId);

        // Act
        HttpStatusCode? status = null;
        string? reason = null;
        string? answer = null;
        RunExecution? afterwards = null;
        var logged = world.World.Application.Logs.Entries.Count;
        var requests = await world.GoogleRequestsDuringAsync(async () =>
        {
            using var response = await HeldRemovalsApi.SendAsync(browser, world.FlowId, choice, shown);
            status = response.StatusCode;
            reason = await HeldRemovalsApi.ReasonAsync(response);
            answer = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            afterwards = await world.RunAsync();
        });

        // Assert
        Assert.Equal(30, shown.Count);
        Assert.Equal((HttpStatusCode.Conflict, HeldRemovalsApi.Changed), (status, reason));
        Assert.Empty(requests);
        Assert.Equal(new RunExecution.NotStarted(RunNotStartedReason.FlowNotActive), afterwards);
        Assert.Equal(100, world.Visible.Count);
        var flow = await world.World.FlowAsync(world.FlowId);
        Assert.Equal(
            (before.Version, FlowState.Paused, (PauseReason?)PauseReason.RemovalsHeld, false, before.NextDueAt),
            (flow.Version, flow.State, flow.PauseReason, flow.GuardWaivedForNextRun, flow.NextDueAt));
        var links = await world.World.LinksAsync(world.FlowId);
        Assert.Equal((100, 35), (links.Count(link => link.State == LinkState.Active), links.Count(link => link.HeldForRemovalAt is not null)));
        var item = Assert.Single(await AttentionItemsAsync(browser));
        Assert.Equal(35, item.GetProperty("details").GetProperty("count").GetInt32());

        // The refusal and what was logged for it name no appointment: the held events' titles are in the list only.
        Assert.Contains(item.GetProperty("heldRemovals").EnumerateArray().SelectMany(group => group.GetProperty("events").EnumerateArray()), held => held.GetProperty("title").GetString()?.StartsWith("Contoso review", StringComparison.Ordinal) == true);
        Assert.DoesNotContain("Contoso review", answer, StringComparison.Ordinal);
        var refusal = Assert.Single(world.World.Application.Logs.Entries.Skip(logged), entry => entry.Category == typeof(ResolveHeldRemovals).FullName);
        Assert.Contains("named 30 held links, and 35 are held now", refusal.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(world.World.Application.Logs.Entries.Skip(logged), entry => entry.Message.Contains("Contoso review", StringComparison.Ordinal) || entry.Exception is not null);

        // The answer for the 35 the list shows now is taken.
        Assert.Equal(HttpStatusCode.NoContent, await HeldRemovalsApi.AnswerAsync(browser, world.FlowId, choice));
        await world.RunExpectingAsync();
        Assert.Equal(choice == "remove" ? 65 : 100, world.Visible.Count);
        Assert.Empty(await AttentionItemsAsync(browser));
    }

    // REQ-027, first scenario.
    [Fact]
    public async Task Rebaseline_MirroredMeetingNowTenDaysAgoWithASevenDayWindowBack_RetiresItsLinkAndKeepsTheMirror()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso retrospective", Today.AddDays(-5).AddHours(9), TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        await AdvanceAsync(world, TimeSpan.FromDays(5));

        // Act
        Run? run = null;
        var requests = await world.GoogleRequestsDuringAsync(async () => run = await world.RunExpectingAsync());

        // Assert
        Assert.Equal(RunReason.Rebaseline, run!.Reason);
        Assert.Empty(MirrorWorld.WithoutLists(requests));
        Assert.Equal(LinkState.Retired, (await world.LinkAsync(id)).State);
        Assert.NotNull(world.MirrorOf(id) is { IsCancelled: false } mirror ? mirror : null);
        var item = Assert.Single(await world.ItemsAsync(run));
        Assert.Equal((RunItemAction.Retired, (await world.LinkAsync(id)).Id), (item.Action, item.LinkId));
        Assert.Equal(1, run.Counts.Retired);
    }

    // REQ-027, second scenario: the snapshot of a re-baseline never reads the delta, so the deletion reaches the run only
    // through the reconcile.
    [Fact]
    public async Task Rebaseline_LinkedEventDeletedWithoutADeltaNotice_ConfirmsItAndRemovesItsMirror()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", MirrorWorld.NextWeek, TimeSpan.FromHours(1));
        var kept = world.Graph.Add("Fabrikam review", MirrorWorld.NextWeek.AddDays(1), TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        world.Graph.Delete(id);

        // Act
        var reads = await GraphReadsByIdDuringAsync(world, () => world.RunExpectingAsync());

        // Assert: the run was a re-baseline that read no delta link.
        Assert.Equal([id], reads);
        Assert.Equal(MirrorEventId.For(world.FlowId, kept, 0), Assert.Single(world.Visible).Id);
        Assert.DoesNotContain(await world.World.LinksAsync(world.FlowId), link => link.SourceKey == id);
    }

    // REQ-027, third scenario.
    [Fact]
    public async Task Rebaseline_LinkedEvent125DaysAheadOfA120DayWindow_LeavesItsMirrorAndLinkUnchanged()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso annual planning", Today.AddDays(100).AddHours(9), TimeSpan.FromHours(2));
        await world.RunExpectingAsync();
        world.Graph.Move(id, Today.AddDays(125).AddHours(9));
        await world.RunExpectingAsync();
        var before = await world.LinkAsync(id);
        Assert.Equal(Today.AddDays(125).AddHours(9), before.StartUtc);
        await NextRebaselineAsync(world);

        // Act
        Run? run = null;
        var reads = await GraphReadsByIdDuringAsync(world, async () =>
        {
            var google = await world.GoogleRequestsDuringAsync(async () => run = await world.RunExpectingAsync());
            Assert.Empty(MirrorWorld.WithoutLists(google));
        });

        // Assert
        Assert.Equal(RunReason.Rebaseline, run!.Reason);
        Assert.Empty(reads);
        var after = await world.LinkAsync(id);
        Assert.Equal((LinkState.Active, before.Etag, before.StartUtc, before.LastSyncAt), (after.State, after.Etag, after.StartUtc, after.LastSyncAt));
        Assert.NotNull(world.MirrorOf(id) is { IsCancelled: false } mirror ? mirror : null);
    }

    // REQ-020, second scenario, with the guard.
    [Fact]
    public async Task Run_SeriesEditedThisAndFollowingWithFewerRemovalsThanTheThreshold_DoesNotPauseTheFlow()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        var series = world.Graph.AddSeries("Contoso weekly", Today.AddDays(2).AddHours(9), TimeSpan.FromMinutes(30), count: 10);
        await world.RunExpectingAsync();
        world.Graph.SplitSeries(FakeGraphCalendar.OccurrenceId(series, 5), details => details with { Subject = "Contoso weekly, new room" });

        // Act
        var run = await world.RunExpectingAsync();

        // Assert
        Assert.Equal(FlowState.Active, (await world.World.FlowAsync(world.FlowId)).State);
        Assert.Equal(5, run.Counts.Removed);
        Assert.Equal(10, world.Visible.Count);
        Assert.Empty(await AttentionItemsAsync(browser));
    }

    // A single event made recurring keeps its id as the series master's: the snapshot lacks it, and the reconcile's read
    // answers the removal.
    [Fact]
    public async Task Rebaseline_LinkedSingleEventNowASeriesMaster_IsConfirmedWithAReadAndItsMirrorRemoved()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso sync", MirrorWorld.NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        await NextRebaselineAsync(world);
        world.Graph.MakeRecurring(id, 3);

        // Act
        Run? run = null;
        var reads = await GraphReadsByIdDuringAsync(world, async () => run = await world.RunExpectingAsync());

        // Assert
        Assert.Equal(RunReason.Rebaseline, run!.Reason);
        Assert.Equal([id], reads);
        Assert.Null(world.MirrorOf(id) is { IsCancelled: false } mirror ? mirror : null);
        Assert.DoesNotContain(await world.World.LinksAsync(world.FlowId), link => link.SourceKey == id);
        Assert.Equal(3, world.Visible.Count);
    }

    // REQ-025, third scenario: crash point 5.
    [Fact]
    public async Task Rebaseline_ProcessKilledDuringItsApply_KeepsTheOldDeltaLinkAndTheNextRunEndsWithOneMirrorPerEvent()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var ids = Enumerable.Range(0, 10).Select(index => world.Graph.Add($"Contoso review {index}", Start(index), TimeSpan.FromHours(1))).ToList();
        await world.RunExpectingAsync();
        await NextRebaselineAsync(world);
        var cursorBefore = (await world.World.FlowAsync(world.FlowId)).CursorJson;
        world.Graph.Delete(ids[0]);
        world.Graph.Delete(ids[1]);
        world.Graph.Rename(ids[2], "Contoso review, new agenda");
        var added = Enumerable.Range(10, 5).Select(index => world.Graph.Add($"Fabrikam workshop {index}", Start(index), TimeSpan.FromHours(1))).ToList();
        var kill = ProcessKill.At(world.World, RunHook.DuringRebaselineApply, occurrence: 4);
        await Assert.ThrowsAsync<ProcessKilledException>(() => world.RunAsync());
        world.World.AtHook = null;
        world.World.RestartOn(kill.Copy!);
        Assert.Equal(cursorBefore, (await world.World.FlowAsync(world.FlowId)).CursorJson);

        // Act
        var run = await world.RunExpectingAsync();

        // Assert
        Assert.Equal(RunReason.Rebaseline, run.Reason);
        Assert.NotEqual(cursorBefore, (await world.World.FlowAsync(world.FlowId)).CursorJson);
        string[] events = [.. ids.Skip(2), .. added];
        Assert.Equal(events.Length, world.Visible.Count);
        Assert.All(events, id => Assert.Equal(MirrorEventId.For(world.FlowId, id, 0), world.MirrorOf(id)!.Id));
        Assert.Equal("Contoso review, new agenda", world.MirrorOf(ids[2])!.Title);
        Assert.Equal(events.Order(StringComparer.Ordinal), (await world.World.LinksAsync(world.FlowId)).Select(link => link.SourceKey).Order(StringComparer.Ordinal));
    }

    // A kill after a confirmed candidate's mirror was deleted and before its link was saved: the old delta link stays,
    // the next re-baseline lacks the event again, reads it again and finishes the removal (Google's 404 on the delete
    // counts as done).
    [Fact]
    public async Task Rebaseline_ProcessKilledAfterACandidatesMirrorWasDeleted_TheNextRunConfirmsItAgainAndFinishesTheRemoval()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var ids = Enumerable.Range(0, 10).Select(index => world.Graph.Add($"Contoso review {index}", Start(index), TimeSpan.FromHours(1))).ToList();
        await world.RunExpectingAsync();
        await NextRebaselineAsync(world);
        var cursorBefore = (await world.World.FlowAsync(world.FlowId)).CursorJson;
        world.Graph.Delete(ids[0]);
        world.Graph.Delete(ids[1]);
        var kill = ProcessKill.At(world.World, RunHook.AfterTargetWrite, occurrence: 1);
        await Assert.ThrowsAsync<ProcessKilledException>(() => world.RunAsync());
        world.World.AtHook = null;
        world.World.RestartOn(kill.Copy!);
        Assert.Equal(cursorBefore, (await world.World.FlowAsync(world.FlowId)).CursorJson);
        Assert.Equal(10, (await world.World.LinksAsync(world.FlowId)).Count);

        // Act
        var reads = await GraphReadsByIdDuringAsync(world, () => world.RunExpectingAsync());

        // Assert
        Assert.Equal(ids.Take(2).Order(StringComparer.Ordinal), reads.Order(StringComparer.Ordinal));
        Assert.NotEqual(cursorBefore, (await world.World.FlowAsync(world.FlowId)).CursorJson);
        Assert.Equal(8, world.Visible.Count);
        Assert.Equal(ids.Skip(2).Order(StringComparer.Ordinal), (await world.World.LinksAsync(world.FlowId)).Select(link => link.SourceKey).Order(StringComparer.Ordinal));
    }

    // A kill while a run that the guard will hold is in progress writes nothing: after the restart the flow is active
    // with its old cursor and no marks, and the next run holds again. The hold itself is all on disk: after another
    // restart "Remove them" lets the next run remove the 30 mirrors.
    [Fact]
    public async Task HeldRun_ProcessKilledBeforeItsFinish_LeavesNothingAndTheHoldThatFollowsSurvivesARestart()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var (singles, _, _) = Seed100(world);
        await world.RunExpectingAsync();
        await NextRebaselineAsync(world);
        var cursorBefore = (await world.World.FlowAsync(world.FlowId)).CursorJson;
        foreach (var id in singles.Take(30))
        {
            world.Graph.Delete(id);
        }

        var kill = ProcessKill.At(world.World, RunHook.AfterBatchRead);
        await Assert.ThrowsAsync<ProcessKilledException>(() => world.RunAsync());
        world.World.AtHook = null;
        world.World.RestartOn(kill.Copy!);
        var afterKill = await world.World.FlowAsync(world.FlowId);
        Assert.Equal((FlowState.Active, cursorBefore), (afterKill.State, afterKill.CursorJson));
        Assert.DoesNotContain(await world.World.LinksAsync(world.FlowId), link => link.HeldForRemovalAt is not null || link.State != LinkState.Active);

        // Act
        await world.RunExpectingAsync(RunOutcome.Held);
        world.World.Restart(TimeSpan.FromMinutes(5));
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        var held = Assert.Single(await AttentionItemsAsync(browser));
        var status = await HeldRemovalsApi.AnswerAsync(browser, world.FlowId, "remove");
        await world.RunExpectingAsync();

        // Assert
        Assert.Equal(30, held.GetProperty("details").GetProperty("count").GetInt32());
        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Equal(70, world.Visible.Count);
        var flow = await world.World.FlowAsync(world.FlowId);
        Assert.Equal((FlowState.Active, false), (flow.State, flow.GuardWaivedForNextRun));
        Assert.DoesNotContain(await world.World.LinksAsync(world.FlowId), link => link.HeldForRemovalAt is not null);
    }

    // A re-baseline whose read fails after its first page has no snapshot: the run fails, nothing is a candidate, no
    // event is read by id, no mirror is touched and the old cursor stays.
    [Fact]
    public async Task Rebaseline_ReadFailsAfterItsFirstPage_MakesNoCandidateAndTouchesNothing()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        Seed100(world);
        await world.RunExpectingAsync();
        await NextRebaselineAsync(world);
        var cursorBefore = (await world.World.FlowAsync(world.FlowId)).CursorJson;
        var deltaRequests = 0;
        world.Graph.WhileInFlight = (request, _) =>
        {
            if (request.Call == GraphCall.Delta && Interlocked.Increment(ref deltaRequests) == 2)
            {
                world.Graph.FailNext(GraphFault.Forbidden, GraphCall.Delta);
            }

            return Task.CompletedTask;
        };

        // Act
        Run? run = null;
        var reads = await GraphReadsByIdDuringAsync(world, async () =>
        {
            var google = await world.GoogleRequestsDuringAsync(async () => run = await world.RunExpectingAsync(RunOutcome.Failed));
            Assert.Empty(google);
        });

        // Assert
        Assert.Equal(2, deltaRequests);
        Assert.Empty(reads);
        Assert.Empty(await world.ItemsAsync(run!));
        var flow = await world.World.FlowAsync(world.FlowId);
        Assert.Equal((FlowState.Active, cursorBefore), (flow.State, flow.CursorJson));
        Assert.All(await world.World.LinksAsync(world.FlowId), link => Assert.Equal((LinkState.Active, (DateTime?)null), (link.State, link.HeldForRemovalAt)));
        Assert.Equal(100, world.Visible.Count);
    }

    private static DateTime Start(int index) => Today.AddDays(2).AddHours(8 + (index * 12));

    // 80 single events and a daily series of 20 occurrences, all inside the window.
    private static (List<string> Singles, string Series, IReadOnlyList<string> Occurrences) Seed100(MirrorWorld world)
    {
        var singles = Enumerable.Range(0, 80).Select(index => world.Graph.Add($"Contoso review {index}", Start(index), TimeSpan.FromHours(1))).ToList();
        var series = world.Graph.AddSeries("Contoso daily", Today.AddDays(3).AddHours(7), TimeSpan.FromMinutes(30), count: 20, interval: TimeSpan.FromDays(1));
        return (singles, series, world.Graph.OccurrenceIds(series, Today.AddDays(-7), Today.AddDays(120)));
    }

    // Past the flow's next re-baseline, so the next scheduled run is one.
    private static async Task NextRebaselineAsync(MirrorWorld world)
    {
        var due = (await world.World.FlowAsync(world.FlowId)).NextRebaselineAt!.Value;
        await AdvanceAsync(world, due - world.World.Clock.GetUtcNow().UtcDateTime + TimeSpan.FromMinutes(1));
    }

    private static async Task AdvanceAsync(MirrorWorld world, TimeSpan time)
    {
        world.World.Clock.Advance(time);
        await world.World.Application.Services.GetRequiredService<InstanceLeaseHolder>().TakeOrRenewAsync(TestContext.Current.CancellationToken);
    }

    // The ids of the events Graph was asked for one by one while the work ran.
    private static async Task<IReadOnlyList<string>> GraphReadsByIdDuringAsync(MirrorWorld world, Func<Task> work)
    {
        var before = world.Graph.Requests.Count;
        await work();
        return [.. world.Graph.Requests.Skip(before).Where(request => request.Call == GraphCall.Event).Select(request => Uri.UnescapeDataString(request.Address.AbsolutePath.Split('/')[^1]))];
    }

    private static async Task<IReadOnlyList<JsonElement>> AttentionItemsAsync(Browser browser, string state = "open")
    {
        using var response = await browser.SendAsync(HttpMethod.Get, $"/api/attention?state={state}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return [.. document.RootElement.GetProperty("items").EnumerateArray().Where(item => item.GetProperty("subject").GetProperty("kind").GetString() == "flow").Select(item => item.Clone())];
    }
}

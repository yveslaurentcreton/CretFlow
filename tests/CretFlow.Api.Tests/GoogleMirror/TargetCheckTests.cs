using System.Net;
using System.Text.Json;
using CretFlow.Api.Attention;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using CretFlow.Api.Tests.Runs;
using CretFlow.Connectors.Google.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.GoogleMirror;

// The target-side check of a re-baseline (REQ-036, REQ-037, the target half of REQ-027) over the whole mirror chain: the
// real Microsoft 365 trigger against the fake Graph, the real shape and the real Google action against the fake Google
// calendar. A scheduled re-baseline is reached by moving the clock past the flow's next re-baseline.
public sealed class TargetCheckTests
{
    private static readonly DateTime NextWeek = MirrorWorld.NextWeek;
    private static readonly Guid OtherFlowId = new("00000000-0000-0000-0000-000000000042");

    // REQ-036, first scenario, the reconcile half.
    [Fact]
    public async Task Rebaseline_TheOwnersUntaggedEventsAndAnotherFlowsMirrors_ChangesOrRemovesNoneOfThem()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var untouched = new[]
        {
            world.Google.AddOwnEvent(MirrorWorld.CalendarId, "Dentist", GoogleEventTime.At(NextWeek), GoogleEventTime.At(NextWeek.AddHours(1))),
            world.Google.AddOwnEvent(MirrorWorld.CalendarId, "Holiday", GoogleEventTime.OnDate(DateOnly.FromDateTime(NextWeek.AddDays(2))), GoogleEventTime.OnDate(DateOnly.FromDateTime(NextWeek.AddDays(3)))),
            ForeignMirror(world, "other-source-1", NextWeek.AddDays(1)),
            ForeignMirror(world, "other-source-2", NextWeek.AddDays(5)),
        };
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        world.Google.DeleteByHand(untouched[3].Id);
        var before = untouched.Select(own => world.Google.Event(MirrorWorld.CalendarId, own.Id)!.Json).ToList();
        await NextRebaselineAsync(world);

        // Act
        var requests = await world.GoogleRequestsDuringAsync(() => world.RunExpectingAsync());

        // Assert
        Assert.Equal(before, untouched.Select(own => world.Google.Event(MirrorWorld.CalendarId, own.Id)!.Json));
        Assert.DoesNotContain(requests, request => untouched.Any(own => request.Address.AbsolutePath.EndsWith(own.Id, StringComparison.Ordinal)));
        Assert.Equal(["GET"], MirrorWorld.Methods(requests));
    }

    // REQ-036, second scenario.
    [Fact]
    public async Task Rebaseline_TaggedEventOfThisFlowWithoutALink_IsRemovedAndRecordedAsAnOrphan()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var orphan = Orphan(world, "source-gone-1", NextWeek.AddDays(1));
        await NextRebaselineAsync(world);

        // Act
        var run = await world.RunExpectingAsync();

        // Assert
        Assert.True(world.Google.Event(MirrorWorld.CalendarId, orphan.Id)!.IsCancelled);
        Assert.Single(world.Visible);
        var item = Assert.Single(await world.ItemsAsync(run));
        Assert.Equal((RunItemAction.Removed, RunItemNotes.Orphan, (Guid?)null), (item.Action, item.Note, item.LinkId));
        Assert.Equal((RunValues.SourceKeyHash("source-gone-1"), (DateTime?)NextWeek.AddDays(1)), (item.SourceKeyHash, item.EventStartUtc));
        Assert.Equal(1, run.Counts.Removed);
        var shown = Assert.Single((await HistoryApi.GetAsync(browser, $"/api/runs/{run.Id}")).GetProperty("items").EnumerateArray());
        Assert.Equal(("removed", "orphan"), (shown.GetProperty("action").GetString(), shown.GetProperty("note").GetString()));
    }

    // REQ-037, first scenario.
    [Fact]
    public async Task Rebaseline_MirrorRenamedByHand_HasItsMappedTitleAgainAndTheItemSaysItWasEditedInGoogle()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var mapped = world.MirrorOf(id)!.Title;
        world.Google.EditByHand(world.MirrorOf(id)!.Id, "Renamed by hand");
        await NextRebaselineAsync(world);

        // Act
        Run? run = null;
        var requests = await world.GoogleRequestsDuringAsync(async () => run = await world.RunExpectingAsync());

        // Assert
        var mirror = world.MirrorOf(id)!;
        Assert.Equal(mapped, mirror.Title);
        Assert.Equal(["GET", "PUT"], MirrorWorld.Methods(requests));
        Assert.Equal(mirror.ETag, (await world.LinkAsync(id)).Etag);
        var item = Assert.Single(await world.ItemsAsync(run!));
        Assert.Equal((RunItemAction.Updated, RunItemNotes.EditedInGoogle), (item.Action, item.Note));
        Assert.Equal((await world.LinkAsync(id)).Id, item.LinkId);
    }

    // REQ-037, second scenario, the reconcile half.
    [Fact]
    public async Task Rebaseline_MirrorDeletedByHandWithoutASourceChange_ExistsAgainUnderGenerationOneAndTheItemSaysItWasDeletedInGoogle()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var mapped = world.MirrorOf(id)!.Title;
        world.Google.DeleteByHand(world.MirrorOf(id)!.Id);
        await NextRebaselineAsync(world);

        // Act
        var run = await world.RunExpectingAsync();

        // Assert
        var mirror = Assert.Single(world.Visible);
        Assert.Equal((world.MirrorOf(id, 1)!.Id, mapped), (mirror.Id, mirror.Title));
        var link = await world.LinkAsync(id);
        Assert.Equal((1, mirror.Id, mirror.ETag), (link.Generation, link.TargetId, link.Etag));
        var item = Assert.Single(await world.ItemsAsync(run));
        Assert.Equal((RunItemAction.Recreated, RunItemNotes.DeletedInGoogle, (Guid?)link.Id), (item.Action, item.Note, item.LinkId));
    }

    [Fact]
    public async Task Rebaseline_EventTaggedWithThisFlowButWithoutASourceTag_IsLeftAlone()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var tagged = world.Google.AddOwnEvent(MirrorWorld.CalendarId, "Fabrikam call", GoogleEventTime.At(NextWeek.AddDays(1)), GoogleEventTime.At(NextWeek.AddDays(1).AddHours(1)), new Dictionary<string, string> { [MirrorTags.FlowKey] = MirrorTags.FlowValue(world.FlowId) });
        await NextRebaselineAsync(world);

        // Act
        var run = await world.RunExpectingAsync();

        // Assert
        Assert.Equal(tagged.Json, world.Google.Event(MirrorWorld.CalendarId, tagged.Id)!.Json);
        Assert.Empty(await world.ItemsAsync(run));
    }

    // A mirror whose link the window's past edge retired stays on Google as history: listed in the check's margin, it
    // is followed by a link and is no orphan.
    [Fact]
    public async Task Rebaseline_MirrorOfARetiredLinkJustBeforeTheWindow_StaysOnGoogle()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso retrospective", MirrorWorld.Today.AddDays(-6).AddHours(20), TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        world.World.Clock.Advance(TimeSpan.FromDays(2));
        await world.World.Application.Services.GetRequiredService<InstanceLeaseHolder>().TakeOrRenewAsync(TestContext.Current.CancellationToken);

        // Act
        Run? run = null;
        var requests = await world.GoogleRequestsDuringAsync(async () => run = await world.RunExpectingAsync());

        // Assert
        Assert.Equal((RunReason.Rebaseline, LinkState.Retired), (run!.Reason, (await world.LinkAsync(id)).State));
        Assert.Equal(["GET"], MirrorWorld.Methods(requests));
        Assert.False(world.MirrorOf(id)!.IsCancelled);
    }

    // A check that wrote the next generation and stopped before its link was saved leaves that mirror unlinked: the next
    // check adopts it through the recreation and does not remove it as an orphan.
    [Fact]
    public async Task Rebaseline_DeletedMirrorWhoseNextGenerationExistsUnlinked_AdoptsItAndRemovesNothing()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        world.Google.DeleteByHand(world.MirrorOf(id)!.Id);
        var written = world.Google.AddOwnEvent(MirrorWorld.CalendarId, "Contoso review", GoogleEventTime.At(NextWeek), GoogleEventTime.At(NextWeek.AddHours(1)), MirrorTags.ForMirror(world.FlowId, id), MirrorEventId.For(world.FlowId, id, 1));
        await NextRebaselineAsync(world);

        // Act
        var run = await world.RunExpectingAsync();

        // Assert
        Assert.Equal(written.Id, Assert.Single(world.Visible).Id);
        Assert.Equal(1, (await world.LinkAsync(id)).Generation);
        var item = Assert.Single(await world.ItemsAsync(run));
        Assert.Equal((RunItemAction.Recreated, RunItemNotes.DeletedInGoogle), (item.Action, item.Note));
        Assert.DoesNotContain(world.Google.Requests, request => request.Method == HttpMethod.Delete);
    }

    [Fact]
    public async Task Rebaseline_TheStopMarkerBesideAsManyOrphansAsTheGuardAllows_LeavesTheMarkerAndDoesNotCountIt()
    {
        // Arrange: the guard's minimum is 20; with the marker counted, 21 removals would be above it.
        using var world = await MirrorWorld.StartAsync();
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var marker = world.Google.AddOwnEvent(MirrorWorld.CalendarId, "CretFlow stopped", GoogleEventTime.At(NextWeek.AddDays(-1)), GoogleEventTime.At(NextWeek.AddDays(-1).AddMinutes(30)), MirrorTags.ForMarker(world.FlowId));
        var orphans = Enumerable.Range(0, 20).Select(index => Orphan(world, $"source-gone-{index}", NextWeek.AddDays(1).AddHours(index))).ToList();
        await NextRebaselineAsync(world);

        // Act
        var run = await world.RunExpectingAsync();

        // Assert
        Assert.Equal(marker.Json, world.Google.Event(MirrorWorld.CalendarId, marker.Id)!.Json);
        Assert.All(orphans, orphan => Assert.True(world.Google.Event(MirrorWorld.CalendarId, orphan.Id)!.IsCancelled));
        var items = await world.ItemsAsync(run);
        Assert.Equal(20, items.Count);
        Assert.All(items, item => Assert.Equal((RunItemAction.Removed, RunItemNotes.Orphan), (item.Action, item.Note)));
    }

    // Decided 2026-12-14: the owner sees orphans left alone, on the run and in one attention item without an action.
    [Fact]
    public async Task Rebaseline_MoreOrphansThanTheGuardAllows_RemovesNoneNotesTheRunAndRaisesOneItemWithoutAnAction()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var orphans = Enumerable.Range(0, 21).Select(index => Orphan(world, $"source-gone-{index}", NextWeek.AddDays(1).AddHours(index))).ToList();
        await NextRebaselineAsync(world);

        // Act
        var run = await world.RunExpectingAsync();

        // Assert
        Assert.All(orphans, orphan => Assert.False(world.Google.Event(MirrorWorld.CalendarId, orphan.Id)!.IsCancelled));
        Assert.DoesNotContain(world.Google.Requests, request => request.Method == HttpMethod.Delete);
        Assert.Empty(await world.ItemsAsync(run));
        Assert.Equal((RunReason.Rebaseline, RunNotes.OrphansKept), (run.Reason, run.Note));
        Assert.Equal(RunNotes.OrphansKept, (await HistoryApi.GetAsync(browser, $"/api/runs/{run.Id}")).GetProperty("note").GetString());
        var listed = Assert.Single(await HistoryApi.EntriesAsync(browser, $"?flow={world.FlowId}"), entry => entry.GetProperty("kind").GetString() == "run" && entry.GetProperty("id").GetGuid() == run.Id);
        Assert.Equal(RunNotes.OrphansKept, listed.GetProperty("note").GetString());
        var item = Assert.Single(await OpenFlowItemsAsync(browser));
        Assert.Equal((AttentionKinds.FlowOrphansKept, world.FlowId), (item.GetProperty("kind").GetString(), item.GetProperty("subject").GetProperty("id").GetGuid()));
        var details = item.GetProperty("details");
        Assert.Equal((21, 20, RunNotes.OrphansKept), (details.GetProperty("count").GetInt32(), details.GetProperty("threshold").GetInt32(), details.GetProperty("reason").GetString()));
        Assert.Equal(0, item.GetProperty("actions").GetArrayLength());
        Assert.Equal(FlowState.Active, (await world.World.FlowAsync(world.FlowId)).State);
    }

    // The item is resolved by the next check that no longer finds too many; until then each check updates it.
    [Fact]
    public async Task Rebaseline_OrphansKeptThenFewerAfterTheOwnerDeletedSome_RemovesTheRestAndResolvesTheItem()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var orphans = Enumerable.Range(0, 23).Select(index => Orphan(world, $"source-gone-{index}", NextWeek.AddDays(1).AddHours(index))).ToList();
        await NextRebaselineAsync(world);
        await world.RunExpectingAsync();
        world.Google.DeleteByHand(orphans[0].Id);
        await NextRebaselineAsync(world);
        await world.RunExpectingAsync();
        var stillOpen = Assert.Single(await OpenFlowItemsAsync(browser));
        Assert.Equal(22, stillOpen.GetProperty("details").GetProperty("count").GetInt32());
        world.Google.DeleteByHand(orphans[1].Id);
        world.Google.DeleteByHand(orphans[2].Id);
        await NextRebaselineAsync(world);

        // Act
        var run = await world.RunExpectingAsync();

        // Assert
        Assert.All(orphans, orphan => Assert.True(world.Google.Event(MirrorWorld.CalendarId, orphan.Id)!.IsCancelled));
        Assert.Equal(20, (await world.ItemsAsync(run)).Count(item => item.Note == RunItemNotes.Orphan));
        Assert.Null(run.Note);
        Assert.Empty(await OpenFlowItemsAsync(browser));
        var resolved = Assert.Single(await OpenFlowItemsAsync(browser, "resolved"));
        Assert.Equal(AttentionKinds.FlowOrphansKept, resolved.GetProperty("kind").GetString());
    }

    // REQ-028: the guard counts every removal of the run, the orphans with the removals the apply made.
    [Fact]
    public async Task Rebaseline_OrphansWithinTheGuardAloneButAboveItWithTheRunsOwnRemovals_RemovesNoOrphan()
    {
        // Arrange: 5 removals at the source and 16 orphans are 21, above the minimum of 20.
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        var ids = Enumerable.Range(0, 20).Select(index => world.Graph.Add($"Contoso review {index}", NextWeek.AddHours(index), TimeSpan.FromMinutes(30))).ToList();
        await world.RunExpectingAsync();
        foreach (var id in ids.Take(5))
        {
            world.Graph.Delete(id);
        }

        var orphans = Enumerable.Range(0, 16).Select(index => Orphan(world, $"source-gone-{index}", NextWeek.AddDays(1).AddHours(index))).ToList();
        await NextRebaselineAsync(world);

        // Act
        var run = await world.RunExpectingAsync();

        // Assert
        Assert.Equal(15, world.Visible.Count(mirror => mirror.Title!.StartsWith("Contoso review", StringComparison.Ordinal)));
        Assert.All(orphans, orphan => Assert.False(world.Google.Event(MirrorWorld.CalendarId, orphan.Id)!.IsCancelled));
        Assert.Equal(5, run.Counts.Removed);
        Assert.DoesNotContain(await world.ItemsAsync(run), item => item.Note == RunItemNotes.Orphan);
        var item = Assert.Single(await OpenFlowItemsAsync(browser));
        Assert.Equal((16, 20), (item.GetProperty("details").GetProperty("count").GetInt32(), item.GetProperty("details").GetProperty("threshold").GetInt32()));
    }

    // A run the guard held applies nothing: it does not list the target, and an orphan stays as it is.
    [Fact]
    public async Task Rebaseline_HeldByTheGuard_MakesNoGoogleRequestAndKeepsTheOrphan()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var ids = Enumerable.Range(0, 30).Select(index => world.Graph.Add($"Contoso review {index}", NextWeek.AddHours(index), TimeSpan.FromMinutes(30))).ToList();
        await world.RunExpectingAsync();
        foreach (var id in ids.Take(25))
        {
            world.Graph.Delete(id);
        }

        var orphan = Orphan(world, "source-gone-1", NextWeek.AddDays(1));
        await NextRebaselineAsync(world);

        // Act
        var requests = await world.GoogleRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Held));

        // Assert
        Assert.Empty(requests);
        Assert.Equal(orphan.Json, world.Google.Event(MirrorWorld.CalendarId, orphan.Id)!.Json);
        Assert.Equal(30, world.Visible.Count(mirror => mirror.Title!.StartsWith("Contoso review", StringComparison.Ordinal)));
    }

    // Crash point 2 for the check: the next generation was written, its link not saved. The next check adopts it.
    [Fact]
    public async Task Rebaseline_ProcessKilledAfterTheCheckRecreatedAMirrorBeforeItsLinkWasSaved_TheNextCheckAdoptsItAndOneMirrorExists()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        world.Google.DeleteByHand(world.MirrorOf(id)!.Id);
        await NextRebaselineAsync(world);
        var kill = ProcessKill.At(world.World, RunHook.AfterTargetWrite);
        await Assert.ThrowsAsync<ProcessKilledException>(() => world.RunAsync());
        world.World.AtHook = null;
        world.World.RestartOn(kill.Copy!);
        Assert.Equal(0, (await world.LinkAsync(id)).Generation);
        Assert.Equal(world.MirrorOf(id, 1)!.Id, Assert.Single(world.Visible).Id);

        // Act
        var run = await world.RunExpectingAsync();

        // Assert
        var mirror = Assert.Single(world.Visible);
        Assert.Equal(world.MirrorOf(id, 1)!.Id, mirror.Id);
        var link = await world.LinkAsync(id);
        Assert.Equal((1, mirror.Id, mirror.ETag), (link.Generation, link.TargetId, link.Etag));
        Assert.Equal(2, world.Google.Events(MirrorWorld.CalendarId).Count);
        Assert.DoesNotContain(world.Google.Requests, request => request.Method == HttpMethod.Delete);
        var item = Assert.Single(await world.ItemsAsync(run));
        Assert.Equal((RunItemAction.Recreated, RunItemNotes.DeletedInGoogle), (item.Action, item.Note));
    }

    // The same for a mirror written over after a hand edit: the next check writes it over once more, and nothing more.
    [Fact]
    public async Task Rebaseline_ProcessKilledAfterTheCheckWroteOverAnEditedMirrorBeforeItsLinkWasSaved_TheNextCheckWritesItOnceMore()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var mapped = world.MirrorOf(id)!.Title;
        world.Google.EditByHand(world.MirrorOf(id)!.Id, "Renamed by hand");
        await NextRebaselineAsync(world);
        var kill = ProcessKill.At(world.World, RunHook.AfterTargetWrite);
        await Assert.ThrowsAsync<ProcessKilledException>(() => world.RunAsync());
        world.World.AtHook = null;
        world.World.RestartOn(kill.Copy!);
        Assert.Equal(mapped, world.MirrorOf(id)!.Title);

        // Act
        var requests = await world.GoogleRequestsDuringAsync(() => world.RunExpectingAsync());

        // Assert
        Assert.Equal(["GET", "PUT"], MirrorWorld.Methods(requests));
        var mirror = Assert.Single(world.Visible);
        Assert.Equal((world.MirrorOf(id)!.Id, mapped), (mirror.Id, mirror.Title));
        Assert.Equal(mirror.ETag, (await world.LinkAsync(id)).Etag);
    }

    // A list that lags behind the calendar lacks a mirror whose source change the apply failed to write: the read finds
    // it unchanged, and the link must keep what the mirror holds, so that the retry still writes the change.
    [Fact]
    public async Task Rebaseline_MirrorMissingFromTheListAfterTheApplyFailedToWriteItsChange_TheRetryStillWritesTheChange()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        world.Graph.Change(id, details => details with { Subject = "Contoso review moved" });
        world.Google.AnswerNext(HttpStatusCode.BadRequest, """{"error":{"code":400,"errors":[{"reason":"invalid"}]}}""");
        world.Google.HiddenFromLists[world.MirrorOf(id)!.Id] = true;
        await NextRebaselineAsync(world);
        await world.RunExpectingAsync(RunOutcome.FailedItems);
        world.Google.HiddenFromLists.Clear();
        world.World.Clock.Advance(RetryItem.Backoff(1));
        await world.World.Application.Services.GetRequiredService<InstanceLeaseHolder>().TakeOrRenewAsync(TestContext.Current.CancellationToken);

        // Act
        await world.RunExpectingAsync();

        // Assert
        Assert.Equal("Contoso review moved", Assert.Single(world.Visible).Title);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "forbidden")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "backendError")]
    [InlineData(HttpStatusCode.InternalServerError, "backendError")]
    [InlineData(HttpStatusCode.BadRequest, "invalid")]
    [InlineData(HttpStatusCode.Gone, "fullSyncRequired")]
    public async Task Rebaseline_LaterPageRefused_ChangesNothingAndRaisesNothing(HttpStatusCode status, string reason)
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        world.Google.EventsPageSize = 2;
        var ids = Enumerable.Range(0, 5).Select(index => world.Graph.Add($"Contoso review {index}", NextWeek.AddDays(index), TimeSpan.FromHours(1))).ToList();
        await world.RunExpectingAsync();
        world.Google.EditByHand(world.MirrorOf(ids[0])!.Id, "Renamed by hand");
        world.Google.DeleteByHand(world.MirrorOf(ids[4])!.Id);
        var orphans = Enumerable.Range(0, 21).Select(index => Orphan(world, $"source-gone-{index}", NextWeek.AddDays(1).AddHours(index))).ToList();
        world.Google.FailNextLaterPage(status, reason, times: 10);
        await NextRebaselineAsync(world);

        // Act
        var run = await world.RunExpectingAsync();

        // Assert
        Assert.Equal("Renamed by hand", world.MirrorOf(ids[0])!.Title);
        Assert.True(world.MirrorOf(ids[4])!.IsCancelled);
        Assert.All(orphans, orphan => Assert.False(world.Google.Event(MirrorWorld.CalendarId, orphan.Id)!.IsCancelled));
        Assert.Empty(await world.ItemsAsync(run));
        Assert.Null(run.Note);
        Assert.Empty(await OpenFlowItemsAsync(browser));
    }

    // A rate limit on a later page whose wait the run's throttle budget cannot pay ends the list: it is not complete and
    // changes nothing.
    [Fact]
    public async Task Rebaseline_LaterPageRateLimitedBeyondTheBudget_ChangesNothing()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        world.Google.EventsPageSize = 2;
        var ids = Enumerable.Range(0, 5).Select(index => world.Graph.Add($"Contoso review {index}", NextWeek.AddDays(index), TimeSpan.FromHours(1))).ToList();
        await world.RunExpectingAsync();
        world.Google.EditByHand(world.MirrorOf(ids[0])!.Id, "Renamed by hand");
        var orphan = Orphan(world, "source-gone-1", NextWeek.AddDays(1));
        world.Google.FailNextLaterPage(HttpStatusCode.TooManyRequests, "rateLimitExceeded", retryAfter: TimeSpan.FromDays(1));
        await NextRebaselineAsync(world);

        // Act
        Run? run = null;
        var requests = await world.GoogleRequestsDuringAsync(async () => run = await world.RunExpectingAsync());

        // Assert
        Assert.Equal(["GET", "GET"], MirrorWorld.Methods(requests));
        Assert.Equal("Renamed by hand", world.MirrorOf(ids[0])!.Title);
        Assert.False(world.Google.Event(MirrorWorld.CalendarId, orphan.Id)!.IsCancelled);
        Assert.Empty(await world.ItemsAsync(run!));
    }

    // REQ-036: the stop marker has the flow's tag; a marker that also carries a source tag is still never an orphan.
    [Fact]
    public async Task Rebaseline_MarkerWithASourceTagAndAMirrorsId_IsLeftAlone()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var tags = new Dictionary<string, string>(MirrorTags.ForMirror(world.FlowId, "source-gone-1")) { [MirrorTags.MarkerKey] = MirrorTags.FlowValue(world.FlowId) };
        var marker = world.Google.AddOwnEvent(MirrorWorld.CalendarId, "CretFlow stopped", GoogleEventTime.At(NextWeek.AddDays(1)), GoogleEventTime.At(NextWeek.AddDays(1).AddMinutes(30)), tags, MirrorEventId.For(world.FlowId, "source-gone-1", 0));
        await NextRebaselineAsync(world);

        // Act
        var run = await world.RunExpectingAsync();

        // Assert
        Assert.Equal(marker.Json, world.Google.Event(MirrorWorld.CalendarId, marker.Id)!.Json);
        Assert.Empty(await world.ItemsAsync(run));
    }

    // An event of the owner that carries this flow's tags but an id Google gave it (a copy made in Google Calendar,
    // say) is not proven a mirror: it stays.
    [Fact]
    public async Task Rebaseline_TaggedLikeAMirrorOfThisFlowButWithAnIdGoogleGave_IsLeftAlone()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var copy = world.Google.AddOwnEvent(MirrorWorld.CalendarId, "Contoso review", GoogleEventTime.At(NextWeek.AddDays(1)), GoogleEventTime.At(NextWeek.AddDays(1).AddHours(1)), MirrorTags.ForMirror(world.FlowId, "source-gone-1"));
        await NextRebaselineAsync(world);

        // Act
        var run = await world.RunExpectingAsync();

        // Assert
        Assert.Equal(copy.Json, world.Google.Event(MirrorWorld.CalendarId, copy.Id)!.Json);
        Assert.DoesNotContain(world.Google.Requests, request => request.Method == HttpMethod.Delete);
        Assert.Empty(await world.ItemsAsync(run));
    }

    // A source event whose mirror the owner deleted in Google because the meeting was cancelled at the source: the
    // re-baseline removes the link and the check does not write the mirror again.
    [Fact]
    public async Task Rebaseline_MirrorDeletedByHandAndItsSourceEventDeleted_IsNotWrittenAgain()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        world.Graph.Add("Fabrikam review", NextWeek.AddDays(1), TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        world.Google.DeleteByHand(world.MirrorOf(id)!.Id);
        world.Graph.Delete(id);
        await NextRebaselineAsync(world);

        // Act
        var run = await world.RunExpectingAsync();

        // Assert
        Assert.Equal("Fabrikam review", Assert.Single(world.Visible).Title);
        Assert.Null(world.MirrorOf(id, 1));
        Assert.DoesNotContain(await world.World.LinksAsync(world.FlowId), link => link.SourceKey == id);
        Assert.DoesNotContain(await world.ItemsAsync(run), item => item.Note is not null);
    }

    // The kept generations go with their flow.
    [Fact]
    public async Task DeleteFlow_WithAKeptGenerationOfARemovedMirror_LeavesNoneOfItsKeptGenerations()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync(definition => FlowSeed.NodeSettings(definition, "shape")["privateAppointments"] = "skip");
        var id = world.Graph.Add("Doctor", NextWeek, TimeSpan.FromHours(1), new FakeEventDetails { IsOrganizer = true, Response = "organizer" });
        await world.RunExpectingAsync();
        world.Graph.SetSensitivity(id, "private");
        await world.RunExpectingAsync();
        var kept = Assert.Single(await world.World.ReadAsync(database => database.RemovedMirrors.ToListAsync()));
        var removedBy = world.World.Clock.GetUtcNow().UtcDateTime;
        Assert.Equal(0, kept.Generation);
        Assert.InRange(kept.RemovedAt, removedBy - TimeSpan.FromMinutes(1), removedBy);

        // Act
        await using (var scope = world.World.Application.Services.CreateAsyncScope())
        {
            Assert.IsType<FlowDeletionOutcome.Deleted>(await scope.ServiceProvider.GetRequiredService<DeleteFlow>().ExecuteAsync(world.FlowId, DeletionChoice.Keep, TestContext.Current.CancellationToken));
        }

        // Assert
        Assert.Empty(await world.World.ReadAsync(database => database.RemovedMirrors.ToListAsync()));
    }

    [Fact]
    public async Task Rebaseline_BareCancelledItemsInTheList_RecreatesTheDeletedMirrorWithoutReadingAnEtagAndLeavesTheUnlinkedOnes()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        world.Google.BareCancelledEventsInLists = true;
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        world.Google.DeleteByHand(world.MirrorOf(id)!.Id);
        var marker = world.Google.AddOwnEvent(MirrorWorld.CalendarId, "CretFlow stopped", GoogleEventTime.At(NextWeek.AddDays(-1)), GoogleEventTime.At(NextWeek.AddDays(-1).AddMinutes(30)), MirrorTags.ForMarker(world.FlowId));
        world.Google.DeleteByHand(marker.Id);
        var orphan = Orphan(world, "source-gone-1", NextWeek.AddDays(1));
        world.Google.DeleteByHand(orphan.Id);
        var cancelledBefore = new[] { world.Google.Event(MirrorWorld.CalendarId, marker.Id)!.Json, world.Google.Event(MirrorWorld.CalendarId, orphan.Id)!.Json };
        await NextRebaselineAsync(world);

        // Act
        Run? run = null;
        var requests = await world.GoogleRequestsDuringAsync(async () => run = await world.RunExpectingAsync());

        // Assert: one list, one insert of generation 1, and no read of any event.
        Assert.Equal(["GET", "POST"], MirrorWorld.Methods(requests));
        Assert.EndsWith("/events", requests[0].Address.AbsolutePath, StringComparison.Ordinal);
        Assert.Equal(world.MirrorOf(id, 1)!.Id, Assert.Single(world.Visible).Id);
        Assert.Equal(cancelledBefore, new[] { world.Google.Event(MirrorWorld.CalendarId, marker.Id)!.Json, world.Google.Event(MirrorWorld.CalendarId, orphan.Id)!.Json });
        var item = Assert.Single(await world.ItemsAsync(run!));
        Assert.Equal((RunItemAction.Recreated, RunItemNotes.DeletedInGoogle), (item.Action, item.Note));
    }

    // The generation of a removed mirror is kept: a source event whose mirror goes and comes back starts at the next
    // generation instead of walking over every cancelled id from 0.
    [Fact]
    public async Task Run_MirrorRemovedAndBack25Times_IsMirroredWithOneInsertForItsNewGenerationAndNeverExhaustsTheGenerations()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync(definition => FlowSeed.NodeSettings(definition, "shape")["privateAppointments"] = "skip");
        var id = world.Graph.Add("Doctor", NextWeek, TimeSpan.FromHours(1), new FakeEventDetails { IsOrganizer = true, Response = "organizer" });
        await world.RunExpectingAsync();
        for (var cycle = 1; cycle < 25; cycle++)
        {
            world.Graph.SetSensitivity(id, "private");
            await world.RunExpectingAsync();
            world.Graph.SetSensitivity(id, "normal");
            await world.RunExpectingAsync();
        }

        world.Graph.SetSensitivity(id, "private");
        await world.RunExpectingAsync();
        Assert.Empty(world.Visible);
        world.Graph.SetSensitivity(id, "normal");

        // Act
        Run? run = null;
        var requests = await world.GoogleRequestsDuringAsync(async () => run = await world.RunExpectingAsync());

        // Assert
        Assert.Equal(["POST"], MirrorWorld.Methods(requests));
        Assert.Equal(world.MirrorOf(id, 25)!.Id, Assert.Single(world.Visible).Id);
        Assert.Equal(25, (await world.LinkAsync(id)).Generation);
        Assert.Equal(RunItemAction.Created, Assert.Single(await world.ItemsAsync(run!)).Action);
        Assert.DoesNotContain(await world.World.ReadAsync(database => Task.FromResult(database.RunItems.ToList())), item => item.ErrorCode is not null);
        Assert.Empty(await world.World.ReadAsync(database => Task.FromResult(database.RemovedMirrors.ToList())));
    }

    [Fact]
    public async Task Rebaseline_ListOverSeveralPages_ReadsEveryPageBeforeTheFirstWriteAndChecksEachMirrorOnce()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        world.Google.EventsPageSize = 2;
        var ids = Enumerable.Range(0, 7).Select(index => world.Graph.Add($"Contoso review {index}", NextWeek.AddDays(index), TimeSpan.FromHours(1))).ToList();
        await world.RunExpectingAsync();
        var titles = ids.ToDictionary(id => id, id => world.MirrorOf(id)!.Title);
        foreach (var id in new[] { ids[1], ids[4] })
        {
            world.Google.EditByHand(world.MirrorOf(id)!.Id, "Renamed by hand");
        }

        foreach (var id in new[] { ids[0], ids[2], ids[5] })
        {
            world.Google.DeleteByHand(world.MirrorOf(id)!.Id);
        }

        await NextRebaselineAsync(world);

        // Act
        Run? run = null;
        var requests = await world.GoogleRequestsDuringAsync(async () => run = await world.RunExpectingAsync());

        // Assert: every page of the list, then the writes, each mirror written once.
        var lists = requests.Count(request => request.Method == HttpMethod.Get);
        Assert.Equal(4, lists);
        Assert.All(requests.Take(lists), request => Assert.Equal(HttpMethod.Get, request.Method));
        var writes = requests.Skip(lists).ToList();
        Assert.Equal(5, writes.Count);
        Assert.Equal(2, writes.Where(request => request.Method == HttpMethod.Put).Select(request => request.Address.AbsolutePath).Distinct().Count());
        Assert.Equal(3, writes.Count(request => request.Method == HttpMethod.Post));
        Assert.Equal(7, world.Visible.Count);
        Assert.All(ids, id => Assert.Equal(titles[id], Assert.Single(world.Visible, mirror => mirror.Tags[MirrorTags.SourceKey] == MirrorTags.SourceHash(id)).Title));
        var items = await world.ItemsAsync(run!);
        Assert.Equal(2, items.Count(item => item is { Action: RunItemAction.Updated, Note: RunItemNotes.EditedInGoogle }));
        Assert.Equal(3, items.Count(item => item is { Action: RunItemAction.Recreated, Note: RunItemNotes.DeletedInGoogle }));
        Assert.Equal(5, items.Select(item => item.LinkId).Distinct().Count());
    }

    [Fact]
    public async Task Rebaseline_ListThatEndsBeforeItsLastPage_ChangesNothing()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        world.Google.EventsPageSize = 2;
        var ids = Enumerable.Range(0, 5).Select(index => world.Graph.Add($"Contoso review {index}", NextWeek.AddDays(index), TimeSpan.FromHours(1))).ToList();
        await world.RunExpectingAsync();
        world.Google.EditByHand(world.MirrorOf(ids[0])!.Id, "Renamed by hand");
        world.Google.DeleteByHand(world.MirrorOf(ids[4])!.Id);
        var orphan = Orphan(world, "source-gone-1", NextWeek.AddDays(1));
        world.Google.FailNextLaterPage(HttpStatusCode.Forbidden, "forbidden");
        await NextRebaselineAsync(world);

        // Act
        Run? run = null;
        var requests = await world.GoogleRequestsDuringAsync(async () => run = await world.RunExpectingAsync());

        // Assert
        Assert.Equal(["GET", "GET"], MirrorWorld.Methods(requests));
        Assert.Equal("Renamed by hand", world.MirrorOf(ids[0])!.Title);
        Assert.True(world.MirrorOf(ids[4])!.IsCancelled);
        Assert.False(world.Google.Event(MirrorWorld.CalendarId, orphan.Id)!.IsCancelled);
        Assert.Empty(await world.ItemsAsync(run!));
    }

    [Fact]
    // With S-046: the check's 404 pauses the flow as any other missing calendar does, with its own item.
    public async Task Rebaseline_TargetCalendarDeleted_PausesTheFlowRaisesItsItemAndKeepsEveryLink()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        world.Google.Delete(MirrorWorld.CalendarId);
        await NextRebaselineAsync(world);

        // Act
        var requests = await world.GoogleRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Paused));

        // Assert: the list was the only Google request.
        Assert.Equal(["GET"], MirrorWorld.Methods(requests));
        Assert.EndsWith("/events", requests[0].Address.AbsolutePath, StringComparison.Ordinal);
        var flow = await world.World.FlowAsync(world.FlowId);
        Assert.Equal((FlowState.Paused, PauseReason.TargetCalendarMissing), (flow.State, flow.PauseReason));
        Assert.Equal(0, (await world.LinkAsync(id)).Generation);
        var item = Assert.Single(await OpenFlowItemsAsync(browser));
        Assert.Equal((AttentionKinds.FlowTargetCalendarMissing, "resumeFlow"), (item.GetProperty("kind").GetString(), item.GetProperty("actions")[0].GetProperty("kind").GetString()));
    }

    // With S-046: the check's list goes through the same refused-token refresh and rate-limit wait as every request.
    [Theory]
    [InlineData(GoogleFault.Unauthorized)]
    [InlineData(GoogleFault.RateLimited)]
    public async Task Rebaseline_ListRefusedOnceForItsTokenOrItsRate_RefreshesOrWaitsAndChecks(GoogleFault fault)
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var mapped = world.MirrorOf(id)!.Title;
        world.Google.EditByHand(world.MirrorOf(id)!.Id, "Renamed by hand");
        await NextRebaselineAsync(world);
        world.Google.FailNext(fault, HttpMethod.Get, retryAfter: fault == GoogleFault.RateLimited ? TimeSpan.FromSeconds(2) : null);

        // Act
        var requests = await world.GoogleRequestsDuringAsync(() => world.RunExpectingAsync());

        // Assert: the same list request twice, then the write.
        Assert.Equal(["GET", "GET", "PUT"], MirrorWorld.Methods(requests));
        Assert.Equal(requests[0].Address, requests[1].Address);
        Assert.Equal(mapped, world.MirrorOf(id)!.Title);
    }

    // A mirror of another flow, as that flow's tags and id make it.
    private static FakeEvent ForeignMirror(MirrorWorld world, string sourceKey, DateTime start) =>
        world.Google.AddOwnEvent(MirrorWorld.CalendarId, "Fabrikam workshop", GoogleEventTime.At(start), GoogleEventTime.At(start.AddHours(1)), MirrorTags.ForMirror(OtherFlowId, sourceKey), MirrorEventId.For(OtherFlowId, sourceKey, 0));

    // A mirror of this flow that no link follows, as a link lost before its delete would leave it.
    private static FakeEvent Orphan(MirrorWorld world, string sourceKey, DateTime start) =>
        world.Google.AddOwnEvent(MirrorWorld.CalendarId, "Old mirror", GoogleEventTime.At(start), GoogleEventTime.At(start.AddHours(1)), MirrorTags.ForMirror(world.FlowId, sourceKey), MirrorEventId.For(world.FlowId, sourceKey, 0));

    private static async Task<IReadOnlyList<JsonElement>> OpenFlowItemsAsync(Browser browser, string state = "open")
    {
        using var response = await browser.SendAsync(HttpMethod.Get, $"/api/attention?state={state}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return [.. document.RootElement.GetProperty("items").EnumerateArray().Where(item => item.GetProperty("subject").GetProperty("kind").GetString() == "flow").Select(item => item.Clone())];
    }

    private static async Task NextRebaselineAsync(MirrorWorld world)
    {
        var due = (await world.World.FlowAsync(world.FlowId)).NextRebaselineAt!.Value;
        world.World.Clock.Advance(due - world.World.Clock.GetUtcNow().UtcDateTime + TimeSpan.FromMinutes(1));
        await world.World.Application.Services.GetRequiredService<InstanceLeaseHolder>().TakeOrRenewAsync(TestContext.Current.CancellationToken);
    }
}

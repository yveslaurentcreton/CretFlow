using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CretFlow.Api.Attention;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using CretFlow.Connectors.Google.Events;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.GoogleMirror;

// The stop marker on the target calendar (REQ-078), over the real mirror chain and the fake Google calendar.
public sealed class StopMarkerTests
{
    private static readonly TimeSpan Delay = TimeSpan.FromMinutes(30);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // REQ-078, first scenario.
    [Fact]
    public async Task Check_FlowPausedByTheGuardFor31Minutes_OneAllDayMarkerForTodayWithReasonAndLinkWithoutAttendeesOrReminders()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.PauseAsync(PauseReason.RemovalsHeld);

        // Act
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));

        // Assert
        var marker = Assert.Single(world.Markers());
        Assert.False(marker.IsCancelled);
        Assert.Equal("[!] CretFlow: Contoso mirror stopped", marker.Title);
        Assert.Equal(GoogleEventTime.OnDate(DateOnly.FromDateTime(MirrorWorld.Today)), marker.Start);
        Assert.Equal(GoogleEventTime.OnDate(DateOnly.FromDateTime(MirrorWorld.Today).AddDays(1)), marker.End);
        Assert.Contains("holds those removals", marker.Description, StringComparison.Ordinal);
        Assert.Contains($"{CretFlowApplication.PublicUrl}flows/{world.FlowId:D}", marker.Description, StringComparison.Ordinal);
        Assert.Contains("10 December 2026 at 09:00 (UTC)", marker.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("attendees", marker.Json, StringComparison.Ordinal);
        Assert.Equal((false, 0), (marker.RemindersUseDefault, marker.ReminderOverrides));
        Assert.Equal("transparent", marker.Transparency);
        Assert.Equal(MirrorTags.ForMarker(world.FlowId).OrderBy(tag => tag.Key), marker.Tags.OrderBy(tag => tag.Key));
        Assert.Equal(MirrorEventId.For(world.FlowId, StopMarker.IdSourceKey, 0), marker.Id);
        var flow = await world.World.FlowAsync(world.FlowId);
        Assert.Equal((marker.Id, (DateOnly?)DateOnly.FromDateTime(MirrorWorld.Today)), (flow.MarkerEventId, flow.MarkerDate));
        Assert.All(world.Google.Requests.Where(request => request.Method != HttpMethod.Get), request => Assert.Contains("sendUpdates=none", request.Address.Query, StringComparison.Ordinal));
    }

    // A flow paused because its definition cannot run is stopped too (S-046), and says so.
    [Fact]
    public async Task Check_FlowPausedForADefinitionThatCannotRun_MarkerSaysItsSettingsCannotRun()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.PauseAsync(PauseReason.DefinitionNotRunnable);

        // Act
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));

        // Assert
        Assert.Contains("settings can no longer run", Assert.Single(world.VisibleMarkers()).Description, StringComparison.Ordinal);
    }

    // The flow's reminder option does not reach the marker.
    [Fact]
    public async Task Check_FlowWithCalendarDefaultReminders_MarkerStillHasNoReminder()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync(definition => FlowSeed.NodeSettings(definition, "target")["reminders"] = "calendarDefault");
        await world.PauseAsync(PauseReason.GoogleQuota);

        // Act
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));

        // Assert
        var marker = Assert.Single(world.VisibleMarkers());
        Assert.Equal((false, 0), (marker.RemindersUseDefault, marker.ReminderOverrides));
        Assert.Contains("usage limit", marker.Description, StringComparison.Ordinal);
    }

    // REQ-078, second scenario.
    [Fact]
    public async Task Check_FlowPausedFor20Minutes_NoMarkerAndNoRequest()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.PauseAsync(PauseReason.RemovalsHeld);
        world.World.Clock.Advance(TimeSpan.FromMinutes(20));

        // Act
        var requests = await world.RequestsDuringCheckAsync();

        // Assert
        Assert.Empty(requests);
        Assert.Empty(world.Markers());
    }

    // REQ-078, third scenario: midnight in the calendar's time zone, which is not UTC's.
    [Fact]
    public async Task Check_ConditionLastsPastMidnightInTheCalendarsTimeZone_MarkerIsOnTheNextDayAndNotOnThePrevious()
    {
        // Arrange: 09:00 UTC on 10 December is 22:00 in Auckland (UTC+13).
        using var world = await MirrorWorld.StartAsync(definition => FlowSeed.NodeSettings(definition, "target")["calendarId"] = "synthetic-calendar-auckland");
        world.Google.Add("synthetic-calendar-auckland", "Contoso", "owner", timeZone: "Pacific/Auckland");
        await world.PauseAsync(PauseReason.SourceReauthorization);
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));
        var first = Assert.Single(world.VisibleMarkers(calendarId: "synthetic-calendar-auckland"));
        Assert.Equal(GoogleEventTime.OnDate(new DateOnly(2026, 12, 10)), first.Start);

        // Act: 00:31 on 11 December in Auckland, still 10 December in UTC.
        await world.CheckAfterAsync(TimeSpan.FromHours(2));

        // Assert
        var marker = Assert.Single(world.Markers(calendarId: "synthetic-calendar-auckland"));
        Assert.Equal(first.Id, marker.Id);
        Assert.False(marker.IsCancelled);
        Assert.Equal(GoogleEventTime.OnDate(new DateOnly(2026, 12, 11)), marker.Start);
        Assert.Equal(GoogleEventTime.OnDate(new DateOnly(2026, 12, 12)), marker.End);
        Assert.Equal((DateOnly?)new DateOnly(2026, 12, 11), (await world.World.FlowAsync(world.FlowId)).MarkerDate);
        Assert.Contains("(Pacific/Auckland)", marker.Description, StringComparison.Ordinal);
    }

    // A check that finds the marker as it should be sends no write.
    [Fact]
    public async Task Check_MarkerAsItShouldBe_ReadsItAndWritesNothing()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.PauseAsync(PauseReason.RemovalsHeld);
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));
        world.World.Clock.Advance(TimeSpan.FromMinutes(1));

        // Act
        var requests = await world.RequestsDuringCheckAsync();

        // Assert
        Assert.Equal(["GET", "GET"], MirrorWorld.Methods(requests));
        Assert.Single(world.Markers());
    }

    // REQ-078, fourth scenario.
    [Theory]
    [InlineData(nameof(HeldRemovalsChoice.Remove))]
    [InlineData(nameof(HeldRemovalsChoice.Keep))]
    public async Task Check_OwnerDecidesOnHeldRemovalsAndTheNextRunSucceeds_MarkerIsGone(string choice)
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.RunExpectingAsync();
        await world.PauseAsync(PauseReason.RemovalsHeld);
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));
        Assert.Single(world.VisibleMarkers());
        await using (var scope = world.World.Application.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ResolveHeldRemovals>().ExecuteAsync(world.FlowId, Enum.Parse<HeldRemovalsChoice>(choice), shown: [], Token);
        }

        // Act
        await world.RunExpectingAsync();
        await world.CheckAfterAsync(TimeSpan.FromMinutes(1));

        // Assert
        Assert.Empty(world.VisibleMarkers());
        Assert.True(Assert.Single(world.Markers()).IsCancelled);
        var flow = await world.World.FlowAsync(world.FlowId);
        Assert.Equal(((string?)null, (DateOnly?)null, 1), (flow.MarkerEventId, flow.MarkerDate, flow.MarkerGeneration));
    }

    // REQ-078, fifth scenario as amended on 2026-12-10.
    [Fact]
    public async Task Check_TwoFlowsWhoseSourcesNeedReauthorization_EachTargetCalendarShowsItsOwnMarker()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        world.Google.Add("synthetic-calendar-fabrikam", "Fabrikam", "owner");
        var otherSource = await FlowSeed.Microsoft365Async(world.World.Application, "Northwind", Connectors.Microsoft365.Microsoft365Scopes.CalendarsReadBasic);
        var definition = FlowSeed.Definition(otherSource, world.TargetId);
        FlowSeed.NodeSettings(definition, "target")["calendarId"] = "synthetic-calendar-fabrikam";
        var otherFlow = await FlowSeed.FlowAsync(world.World.Application, definition, "Northwind mirror");
        await world.World.ChangeFlowAsync(otherFlow, flow => flow.Enable(world.World.Clock.GetUtcNow().UtcDateTime));
        await FlowManagementSeed.RequireReauthorizationAsync(world.World.Application, world.SourceId);
        await FlowManagementSeed.RequireReauthorizationAsync(world.World.Application, otherSource);
        await world.RunExpectingAsync(RunOutcome.Paused);
        Assert.Equal(RunOutcome.Paused, Assert.IsType<RunExecution.Finished>(await world.World.RunAsync(otherFlow)).Outcome);
        Assert.Equal(PauseReason.SourceReauthorization, (await world.World.FlowAsync(otherFlow)).PauseReason);

        // Act
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));

        // Assert
        Assert.Equal("[!] CretFlow: Contoso mirror stopped", Assert.Single(world.VisibleMarkers()).Title);
        Assert.Equal("[!] CretFlow: Northwind mirror stopped", Assert.Single(world.VisibleMarkers(otherFlow, "synthetic-calendar-fabrikam")).Title);
        Assert.Empty(world.Markers(otherFlow));
        Assert.Empty(world.Markers(world.FlowId, "synthetic-calendar-fabrikam"));
        Assert.Contains("signed in again", Assert.Single(world.VisibleMarkers()).Description, StringComparison.Ordinal);
    }

    // REQ-078, sixth scenario: neither for a flow paused for its target, nor for one stopped for its source whose target
    // also needs re-authorization, is any request sent to Google.
    [Theory]
    [InlineData(nameof(PauseReason.TargetReauthorization))]
    [InlineData(nameof(PauseReason.SourceReauthorization))]
    public async Task Check_TargetConnectionNeedsReauthorization_NoMarkerAndNoRequestToGoogle(string reason)
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await FlowManagementSeed.RequireReauthorizationAsync(world.World.Application, world.TargetId);
        await world.PauseAsync(Enum.Parse<PauseReason>(reason));
        world.World.Clock.Advance(TimeSpan.FromMinutes(31));
        var tokenRequests = world.Tokens.RequestCount;

        // Act
        var requests = await world.RequestsDuringCheckAsync();

        // Assert
        Assert.Empty(requests);
        Assert.Equal(tokenRequests, world.Tokens.RequestCount);
        Assert.Empty(world.Markers());
    }

    // A pause for the target's own causes shows no marker, also in the moment the connection is connected again or the
    // calendar is back before the flow resumed: the target is not stopped for a reason the marker speaks of.
    [Theory]
    [InlineData(nameof(PauseReason.TargetReauthorization))]
    [InlineData(nameof(PauseReason.TargetCalendarMissing))]
    public async Task Check_FlowPausedForItsTargetWhileTheTargetIsUsable_NoMarker(string reason)
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.PauseAsync(Enum.Parse<PauseReason>(reason));

        // Act
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));

        // Assert
        Assert.Empty(world.Markers());
    }

    // A marker written before the target needed re-authorization stays known, and goes once the flow mirrors again and
    // the target is connected.
    [Fact]
    public async Task Check_MarkerThenTargetNeedsReauthorization_NothingSentUntilConnectedAgain()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.PauseAsync(PauseReason.SourceReauthorization);
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));
        await FlowManagementSeed.RequireReauthorizationAsync(world.World.Application, world.TargetId);
        await world.World.ChangeFlowAsync(world.FlowId, flow => flow.Disable());

        // Act
        world.World.Clock.Advance(TimeSpan.FromMinutes(1));
        var requests = await world.RequestsDuringCheckAsync();

        // Assert
        Assert.Empty(requests);
        Assert.Single(world.VisibleMarkers());
        Assert.NotNull((await world.World.FlowAsync(world.FlowId)).MarkerEventId);
    }

    // REQ-078, seventh scenario, before any marker exists.
    [Fact]
    public async Task Check_MarkerSwitchedOffOrFlowDisabled_NoMarker()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync(definition => FlowSeed.NodeSettings(definition, "target")["markerEnabled"] = false);
        await world.PauseAsync(PauseReason.RemovalsHeld);
        var disabled = await FlowSeed.FlowAsync(world.World.Application, FlowSeed.Definition(world.SourceId, world.TargetId), "Fabrikam mirror");

        // Act
        var requests = await world.RequestsDuringCheckAsync();
        world.World.Clock.Advance(TimeSpan.FromHours(2));
        requests = [.. requests, .. await world.RequestsDuringCheckAsync()];

        // Assert
        Assert.Empty(requests);
        Assert.Empty(world.Markers());
        Assert.Empty(world.Markers(disabled));
    }

    // REQ-078, seventh scenario: switching it off or disabling the flow removes the marker there is.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Check_MarkerThenSwitchedOffOrDisabled_MarkerIsRemoved(bool disable)
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.PauseAsync(PauseReason.RemovalsHeld);
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));
        Assert.Single(world.VisibleMarkers());
        await world.World.ChangeFlowAsync(world.FlowId, flow =>
        {
            if (disable)
            {
                flow.Disable();
            }
            else
            {
                var definition = JsonNode.Parse(flow.DefinitionJson)!.AsObject();
                FlowSeed.NodeSettings(definition, "target")["markerEnabled"] = false;
                flow.SaveDefinition(FlowDefinition.FromJson(definition.ToJsonString()), world.World.Clock.GetUtcNow().UtcDateTime);
            }
        });

        // Act
        await world.CheckAfterAsync(TimeSpan.FromMinutes(1));

        // Assert
        Assert.Empty(world.VisibleMarkers());
        Assert.Null((await world.World.FlowAsync(world.FlowId)).MarkerEventId);
    }

    // REQ-078, eighth scenario, the overview's half; the target check's half is in TargetCheckTests.
    [Fact]
    public async Task FlowsList_FlowWithAMarker_MirroredCountIgnoresIt()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        world.Graph.Add("Contoso review", MirrorWorld.NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        await world.PauseAsync(PauseReason.RemovalsHeld);
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));
        Assert.Equal(2, world.Visible.Count);
        using var browser = await Browser.WithOwnerAsync(world.World.Application);

        // Act
        var list = await FlowManagementSeed.GetAsync(browser, "/api/flows");

        // Assert
        var flow = Assert.Single(list.GetProperty("flows").EnumerateArray());
        Assert.Equal(1, flow.GetProperty("mirroredCount").GetInt32());
        Assert.Equal(1, flow.GetProperty("linkCount").GetInt32());
    }

    // REQ-078, eighth scenario, the target check's half: the daily re-baseline's check of the calendar (S-048) leaves
    // the marker as it is, and counts it as neither a mirror nor an orphan.
    [Fact]
    public async Task Rebaseline_FlowWithAMarker_TargetCheckLeavesTheMarkerAlone()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        world.Graph.Add("Contoso review", MirrorWorld.NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        await world.PauseAsync(PauseReason.GoogleQuota);
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));
        var marker = Assert.Single(world.VisibleMarkers());
        await world.ChangeFlowAsync(flow =>
        {
            flow.Resume();
            flow.MakeDue(world.World.Clock.GetUtcNow().UtcDateTime);
        });
        var rebaselineAt = (await world.World.FlowAsync(world.FlowId)).NextRebaselineAt!.Value;
        world.World.Clock.Advance(rebaselineAt - world.World.Clock.GetUtcNow().UtcDateTime + TimeSpan.FromMinutes(1));
        await world.World.Application.Services.GetRequiredService<InstanceLeaseHolder>().TakeOrRenewAsync(Token);

        // Act
        Run? run = null;
        var requests = await world.GoogleRequestsDuringAsync(async () => run = await world.RunExpectingAsync());

        // Assert
        Assert.Equal(RunReason.Rebaseline, run!.Reason);
        Assert.Contains(requests, request => request.Method == HttpMethod.Get && request.Address.Query.Contains("privateExtendedProperty", StringComparison.Ordinal));
        Assert.DoesNotContain(requests, request => request.Address.AbsolutePath.EndsWith(marker.Id, StringComparison.Ordinal));
        Assert.Equal(marker.Json, world.Google.Event(MirrorWorld.CalendarId, marker.Id)!.Json);
        Assert.Empty(await world.ItemsAsync(run));
    }

    // S-054: the marker counts as the flow having written to its calendar, so its connections and calendar are fixed.
    [Fact]
    public async Task GetFlow_FlowWhoseOnlyEventIsItsMarker_HasItsConnectionsFixed()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.PauseAsync(PauseReason.SourceReauthorization);
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        var before = await FlowManagementSeed.GetAsync(browser, $"/api/flows/{world.FlowId}");
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));

        // Act
        var after = await FlowManagementSeed.GetAsync(browser, $"/api/flows/{world.FlowId}");

        // Assert
        Assert.Single(world.VisibleMarkers());
        Assert.False(before.GetProperty("connectionsFixed").GetBoolean());
        Assert.True(after.GetProperty("connectionsFixed").GetBoolean());
        Assert.Equal(0, after.GetProperty("mirroredCount").GetInt32());
    }

    // A marker write that fails is written at the next check, and raises no attention item.
    [Fact]
    public async Task Check_MarkerWriteAnswered503_WrittenAtTheNextCheckWithoutAnAttentionItem()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.PauseAsync(PauseReason.RemovalsHeld);
        world.World.Clock.Advance(TimeSpan.FromMinutes(31));
        world.Google.FailNext(GoogleFault.Unavailable, HttpMethod.Post, times: 5);
        await world.CheckAsync();
        Assert.Empty(world.Markers());

        // Act
        await world.CheckAfterAsync(TimeSpan.FromMinutes(1));

        // Assert
        Assert.Single(world.VisibleMarkers());
        var open = await world.World.ReadAsync(database => Task.FromResult(database.AttentionItems.Where(item => item.ResolvedAt == null).Select(item => item.Kind).ToList()));
        Assert.Empty(open);
    }

    // A marker the owner deleted by hand is written again, under the next generation, while the flow is stopped.
    [Fact]
    public async Task Check_MarkerDeletedByHand_WrittenAgainUnderTheNextGeneration()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.PauseAsync(PauseReason.RemovalsHeld);
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));
        var first = Assert.Single(world.Markers());
        world.Google.DeleteByHand(first.Id);

        // Act
        await world.CheckAfterAsync(TimeSpan.FromMinutes(1));

        // Assert
        var marker = Assert.Single(world.VisibleMarkers());
        Assert.Equal(MirrorEventId.For(world.FlowId, StopMarker.IdSourceKey, 1), marker.Id);
        Assert.Equal((marker.Id, 1), ((await world.World.FlowAsync(world.FlowId)).MarkerEventId, (await world.World.FlowAsync(world.FlowId)).MarkerGeneration));
    }

    // A renamed flow's marker says its new name at the next check.
    [Fact]
    public async Task Check_FlowRenamedWhileItsMarkerShows_MarkerIsUpdated()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.PauseAsync(PauseReason.RemovalsHeld);
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));
        await world.World.ReadAsync(async database =>
        {
            await Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.ExecuteSqlRawAsync(database.Database, "UPDATE Flows SET Name = 'Fabrikam mirror'", Token);
            return 0;
        });

        // Act
        await world.CheckAfterAsync(TimeSpan.FromMinutes(1));

        // Assert
        Assert.Equal("[!] CretFlow: Fabrikam mirror stopped", Assert.Single(world.VisibleMarkers()).Title);
    }

    // A calendar that is gone took the marker with it: the flow forgets it.
    [Fact]
    public async Task Check_TargetCalendarDeletedWhileTheMarkerShows_FlowForgetsTheMarker()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.PauseAsync(PauseReason.GoogleQuota);
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));
        world.Google.Delete(MirrorWorld.CalendarId);

        // Act
        await world.CheckAfterAsync(TimeSpan.FromMinutes(1));

        // Assert
        Assert.Null((await world.World.FlowAsync(world.FlowId)).MarkerEventId);
    }

    // A flow deleted with "keep" or "remove" leaves no marker behind.
    [Theory]
    [InlineData("keep")]
    [InlineData("remove")]
    public async Task Delete_FlowWithAMarker_MarkerIsRemovedBeforeTheFlowGoes(string mirrors)
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        world.Graph.Add("Contoso review", MirrorWorld.NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        await world.PauseAsync(PauseReason.RemovalsHeld);
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));
        Assert.Single(world.VisibleMarkers());
        using var browser = await Browser.WithOwnerAsync(world.World.Application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Delete, $"/api/flows/{world.FlowId}", new { mirrors });
        if (mirrors == "remove")
        {
            await DeletionAsync(world);
        }

        // Assert
        Assert.True(response.IsSuccessStatusCode);
        Assert.Empty(world.VisibleMarkers());
        Assert.Empty(await world.World.ReadAsync(database => Task.FromResult(database.Flows.ToList())));
        Assert.Equal(mirrors == "keep" ? 1 : 0, world.Visible.Count);
    }

    // "Keep" whose marker Google does not remove deletes nothing and says so; a try a minute later deletes the flow.
    [Fact]
    public async Task DeleteKeep_MarkerDeleteAnswered503_RefusedWithMarkerNotRemovedAndNothingChanges()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.PauseAsync(PauseReason.RemovalsHeld);
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        world.Google.FailNext(GoogleFault.Unavailable, HttpMethod.Delete, times: 5);

        // Act
        using var refused = await browser.SendAsync(HttpMethod.Delete, $"/api/flows/{world.FlowId}", new { mirrors = "keep" });
        var flow = await world.World.FlowAsync(world.FlowId);
        using var accepted = await browser.SendAsync(HttpMethod.Delete, $"/api/flows/{world.FlowId}", new { mirrors = "keep" });

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("markerNotRemoved", (await refused.Content.ReadFromJsonAsync<JsonObject>(Token))!["reason"]!.GetValue<string>());
        Assert.Equal(FlowState.Paused, flow.State);
        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
        Assert.Empty(world.VisibleMarkers());
    }

    // "Keep" for a flow whose Google connection must be signed in again: the flow is deleted, its marker cannot be removed
    // and stays, and the answer says so, so that the screen can tell the owner to delete it in Google Calendar.
    [Fact]
    public async Task DeleteKeep_TargetNeedsReauthorization_FlowDeletedAndTheAnswerSaysTheMarkerStays()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.PauseAsync(PauseReason.RemovalsHeld);
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));
        Assert.Single(world.VisibleMarkers());
        await FlowManagementSeed.RequireReauthorizationAsync(world.World.Application, world.TargetId);
        using var browser = await Browser.WithOwnerAsync(world.World.Application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Delete, $"/api/flows/{world.FlowId}", new { mirrors = "keep" });

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await response.Content.ReadFromJsonAsync<JsonObject>(Token))!["markerLeft"]!.GetValue<bool>());
        Assert.Empty(await world.World.ReadAsync(database => Task.FromResult(database.Flows.ToList())));
        Assert.Single(world.VisibleMarkers());
    }

    // A delete with "keep" that the owner sends while the check writes the marker (its id saved, the insert not yet
    // sent) must not leave a marker that nothing knows of: the check holds the flow, so the delete cannot meet the
    // write. It is not refused either, as if a run were in progress (S-056): it waits for the check's hold, and then
    // removes the marker the check wrote, and the flow.
    [Fact]
    public async Task DeleteKeep_WhileTheCheckWritesTheMarker_WaitsForTheCheckAndLeavesNoMarkerBehind()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.PauseAsync(PauseReason.RemovalsHeld);
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        Task<HttpResponseMessage>? sent = null;
        world.World.AtHook = async (hook, _) =>
        {
            if (hook == RunHook.MarkerIntended && sent is null)
            {
                sent = browser.SendAsync(HttpMethod.Delete, $"/api/flows/{world.FlowId}", new { mirrors = "keep" });
                await Eventually.WaitUntilAsync("the delete waiting for the check's hold", () => world.World.Application.Logs.Entries.Any(entry =>
                    entry.Category == typeof(FlowRunClaim).FullName && entry.Message.Contains("waits", StringComparison.Ordinal)));
            }
        };

        // Act
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));
        world.World.AtHook = null;
        Assert.NotNull(sent);
        while (await Task.WhenAny(sent, Task.Delay(TimeSpan.FromMilliseconds(10), Token)) != sent)
        {
            world.PacerTime.AdvanceToNextDue(world.World.Clock);
        }

        using var response = await sent.WaitAsync(Eventually.Timeout, Token);

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Single(world.Markers());
        Assert.Empty(world.VisibleMarkers());
        Assert.Empty(await world.World.ReadAsync(database => Task.FromResult(database.Flows.ToList())));
    }

    // "Remove" whose marker Google does not remove stops like a removal of its events: the flow stays, its item says the
    // marker is left (no events remain), and a retry removes the marker and the flow.
    [Fact]
    public async Task DeleteRemove_MarkerDeleteAnswered503_StuckWithItsItemThenTheRetryRemovesMarkerAndFlow()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.PauseAsync(PauseReason.RemovalsHeld);
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        using var started = await browser.SendAsync(HttpMethod.Delete, $"/api/flows/{world.FlowId}", new { mirrors = "remove" });
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        world.Google.FailNext(GoogleFault.Unavailable, HttpMethod.Delete, times: 5);

        // Act
        var stuck = await DeletionAsync(world, expected: DeletionRunEnd.Stuck);
        var item = Assert.Single(await world.AttentionAsync(AttentionKinds.FlowDeletionIncomplete));
        using var retried = await browser.SendAsync(HttpMethod.Post, $"/api/flows/{world.FlowId}/deletion/retry");
        await DeletionAsync(world);

        // Assert
        Assert.Equal(DeletionRunEnd.Stuck, stuck);
        Assert.Equal((DeletionRun.MarkerNotRemoved, (int?)0), (item.Details.Reason, item.Details.Count));
        Assert.Equal(HttpStatusCode.Accepted, retried.StatusCode);
        Assert.Empty(world.VisibleMarkers());
        Assert.Empty(await world.World.ReadAsync(database => Task.FromResult(database.Flows.ToList())));
    }

    // S-056: Google asks to wait when the removal deletes the marker (429, with Retry-After or without, the backoff then).
    // The removal waits within its throttle budget, as it does for a mirror, and the flow goes without the owner: no
    // stuck removal, no item.
    [Theory]
    [InlineData(2)]
    [InlineData(null)]
    public async Task DeleteRemove_MarkerDeleteRateLimited_WaitsWithinTheBudgetAndTheFlowIsDeleted(int? retryAfterSeconds)
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.PauseAsync(PauseReason.RemovalsHeld);
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));
        var markerId = Assert.Single(world.VisibleMarkers()).Id;
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        using var started = await browser.SendAsync(HttpMethod.Delete, $"/api/flows/{world.FlowId}", new { mirrors = "remove" });
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var retryAfter = retryAfterSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : (TimeSpan?)null;
        world.Google.FailNext(GoogleFault.RateLimited, HttpMethod.Delete, times: 2, retryAfter: retryAfter);
        var requestsBefore = world.Google.Requests.Count;
        var before = world.World.Clock.GetUtcNow();

        // Act
        var end = await DeletionAsync(world, stepThroughWaits: true);

        // Assert
        Assert.Equal(DeletionRunEnd.Deleted, end);
        var deletes = world.Google.Requests.Skip(requestsBefore).Where(request => request.Method == HttpMethod.Delete).ToList();
        Assert.Equal(3, deletes.Count);
        Assert.All(deletes, request => Assert.EndsWith($"/events/{markerId}", request.Address.AbsolutePath, StringComparison.Ordinal));
        Assert.True(world.World.Clock.GetUtcNow() - before >= (retryAfter ?? TimeSpan.FromSeconds(1)) * 2);
        Assert.Empty(world.VisibleMarkers());
        Assert.Empty(await world.World.ReadAsync(database => Task.FromResult(database.Flows.ToList())));
    }

    // A wait longer than the removal's throttle budget: the removal stops for now and is due again after an interval,
    // as for a mirror. It is not stuck and raises no item; the next removal deletes the marker and the flow.
    [Fact]
    public async Task DeleteRemove_MarkerDeleteRateLimitedBeyondTheBudget_DueAgainAfterAnIntervalWithoutAnItem()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        await world.PauseAsync(PauseReason.RemovalsHeld);
        await world.CheckAfterAsync(TimeSpan.FromMinutes(31));
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        using var started = await browser.SendAsync(HttpMethod.Delete, $"/api/flows/{world.FlowId}", new { mirrors = "remove" });
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        world.Google.FailNext(GoogleFault.RateLimited, HttpMethod.Delete, retryAfter: TimeSpan.FromDays(1));

        // Act
        var throttled = await DeletionAsync(world, expected: DeletionRunEnd.Throttled);
        var flow = await world.World.FlowAsync(world.FlowId);
        var items = await world.AttentionAsync(AttentionKinds.FlowDeletionIncomplete);
        var markersMeanwhile = world.VisibleMarkers().Count;
        world.World.Clock.Advance(flow.NextDueAt!.Value - world.World.Clock.GetUtcNow().UtcDateTime);
        await world.World.Application.Services.GetRequiredService<InstanceLeaseHolder>().TakeOrRenewAsync(Token);
        await DeletionAsync(world);

        // Assert
        Assert.Equal(DeletionRunEnd.Throttled, throttled);
        Assert.Equal((FlowState.Deleting, false), (flow.State, flow.IsDeletionStuck));
        Assert.Empty(items);
        Assert.Equal(1, markersMeanwhile);
        Assert.Empty(world.VisibleMarkers());
        Assert.Empty(await world.World.ReadAsync(database => Task.FromResult(database.Flows.ToList())));
    }

    // The deletion run removes the mirrors, then the marker, then the flow. The clock moves to each write's slot; with
    // stepThroughWaits also a step at a time while no request comes, so that a wait for Google's rate limit passes.
    private static async Task<DeletionRunEnd> DeletionAsync(MirrorWorld world, DeletionRunEnd expected = DeletionRunEnd.Deleted, bool stepThroughWaits = false)
    {
        await using var scope = world.World.Application.Services.CreateAsyncScope();
        var running = scope.ServiceProvider.GetRequiredService<DeletionRun>().ExecuteAsync(world.FlowId, Token);
        var requests = -1;
        while (await Task.WhenAny(running, Task.Delay(TimeSpan.FromMilliseconds(10), Token)) != running)
        {
            var now = world.Google.Requests.Count;
            if (!world.PacerTime.AdvanceToNextDue(world.World.Clock) && stepThroughWaits && now == requests)
            {
                world.PacerTime.Advance(world.World.Clock, TimeSpan.FromMilliseconds(200));
            }

            requests = now;
        }

        Assert.Equal(expected, await running);
        return await running;
    }
}

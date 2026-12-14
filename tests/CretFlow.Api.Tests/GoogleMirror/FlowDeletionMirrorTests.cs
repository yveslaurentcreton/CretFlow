using System.Net;
using System.Text.Json.Nodes;
using CretFlow.Api.Attention;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using CretFlow.Api.Tests.Runs;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Google.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.GoogleMirror;

// Deleting a mirror flow against the fake Google calendar (REQ-018, REQ-036, S-050): "remove" deletes exactly the
// flow's own mirrors, "keep" leaves them as events no flow touches again, and a removal that loses its grant part way
// is stuck with one attention item until the owner retries or keeps the rest.
public sealed class FlowDeletionMirrorTests
{
    private const int Mirrors = 40;

    // REQ-018 first scenario; REQ-036 first scenario, the deletion half.
    [Fact]
    public async Task Delete_RemoveWithFortyMirrors_RemovesThemAndLeavesTheOwnersAndAnotherFlowsEventsAndTheFlowIsGone()
    {
        // Arrange
        using var world = await MirroredAsync();
        var mirrorIds = world.Visible.Select(mirror => mirror.Id).ToHashSet();
        var ownIds = OwnersEvents(world);
        var otherFlow = await AnotherFlowsMirrorsAsync(world);

        // Act
        var started = Assert.IsType<FlowDeletionOutcome.RemovalStarted>(await DeleteAsync(world, DeletionChoice.Remove));
        var requests = await world.GoogleRequestsDuringAsync(async () => Assert.Equal(DeletionRunEnd.Deleted, await RemoveMirrorsAsync(world)));

        // Assert
        Assert.Equal(Mirrors, started.Remaining);
        Assert.Equal(ownIds.Concat(otherFlow.EventIds).Order(), world.Visible.Select(calendarEvent => calendarEvent.Id).Order());
        var deleted = requests.Where(request => request.Method == HttpMethod.Delete).Select(request => request.Address.AbsolutePath.Split('/')[^1]).ToList();
        Assert.Equal(Mirrors, deleted.Count);
        Assert.Equal(mirrorIds.Order(), deleted.Order());
        Assert.DoesNotContain(requests, request => request.Method != HttpMethod.Delete && request.Method != HttpMethod.Get);
        Assert.False(await world.World.ReadAsync(database => database.Flows.AnyAsync(flow => flow.Id == world.FlowId)));
        Assert.Empty(await world.World.LinksAsync(world.FlowId));
        Assert.Equal(2, (await world.World.LinksAsync(otherFlow.FlowId)).Count);
    }

    // REQ-018 second scenario. The target check of S-048 does not exist yet; the runs of another flow on the same source
    // and calendar, its first one a re-baseline over the whole window, stand for every later run.
    [Fact]
    public async Task Delete_KeepWithFortyMirrors_LeavesThemAndNoLaterRunOfAnyFlowChangesThem()
    {
        // Arrange
        using var world = await MirroredAsync();
        var kept = world.Visible.ToDictionary(mirror => mirror.Id, mirror => (mirror.ETag, mirror.Title));
        var changed = (await world.World.LinksAsync(world.FlowId))[0].SourceKey;

        // Act
        var deleted = await DeleteAsync(world, DeletionChoice.Keep);
        var requests = await world.GoogleRequestsDuringAsync(async () =>
        {
            world.UseFlow(await ActiveFlowAsync(world, "Contoso again"));
            await world.RunExpectingAsync();
            world.Graph.Change(changed, details => details with { Subject = "Contoso sync renamed" });
            await world.RunExpectingAsync();
            Assert.IsType<RunExecution.Finished>(await world.RunAsync(RunReason.Rebaseline));
        });

        // Assert
        Assert.IsType<FlowDeletionOutcome.Deleted>(deleted);
        Assert.Equal(2 * Mirrors, world.Visible.Count);
        Assert.All(kept, mirror => Assert.Equal(mirror.Value, (world.Google.Event(MirrorWorld.CalendarId, mirror.Key)!.ETag, world.Google.Event(MirrorWorld.CalendarId, mirror.Key)!.Title)));
        Assert.DoesNotContain(requests, request => kept.Keys.Any(id => request.Address.AbsolutePath.EndsWith("/" + id, StringComparison.Ordinal)));
    }

    // REQ-018 third scenario: the grant is revoked after 15 removals.
    [Fact]
    public async Task Delete_GrantRevokedAfterFifteenRemovals_IsStuckSayingTwentyFiveRemainUntilARetryAfterReauthorizationOrKeepOnASecondFlow()
    {
        // Arrange
        using var world = await MirroredAsync();
        var firstFlowId = world.FlowId;
        await DeleteAsync(world, DeletionChoice.Remove);
        RevokeAfter(world, removals: 15);

        // Act: the first flow is stuck, then retried after re-authorization.
        var stuck = await RemoveMirrorsAsync(world);
        var stuckFlow = await world.World.FlowAsync(firstFlowId);
        var item = Assert.Single(await OpenItemsAsync(world, firstFlowId));
        var visibleWhenStuck = world.Visible.Count;
        await ReauthorizeAsync(world);
        var retried = Assert.IsType<FlowDeletionOutcome.RemovalStarted>(await RetryAsync(world));
        var finished = await RemoveMirrorsAsync(world);

        // Act: a second flow on the freed source, stuck the same way, is deleted with the rest kept.
        world.UseFlow(await ActiveFlowAsync(world, "Contoso again"));
        await world.RunExpectingAsync();
        await DeleteAsync(world, DeletionChoice.Remove);
        RevokeAfter(world, removals: 15);
        var secondStuck = await RemoveMirrorsAsync(world);
        var keep = await KeepRestAsync(world);

        // Assert
        Assert.Equal((DeletionRunEnd.Stuck, FlowState.Deleting, true), (stuck, stuckFlow.State, stuckFlow.IsDeletionStuck));
        Assert.Equal((AttentionKinds.FlowDeletionIncomplete, (int?)25, AttentionActions.RetryDeletion), (item.Kind, item.Details.Count, item.Details.Action));
        Assert.Equal(25, visibleWhenStuck);
        Assert.Equal(25, retried.Remaining);
        Assert.Equal(DeletionRunEnd.Deleted, finished);
        Assert.False(await world.World.ReadAsync(database => database.Flows.AnyAsync(flow => flow.Id == firstFlowId)));
        Assert.Empty(await world.World.ReadAsync(database => database.AttentionItems.Where(attention => attention.SubjectId == firstFlowId).ToListAsync()));
        Assert.Equal(DeletionRunEnd.Stuck, secondStuck);
        Assert.IsType<FlowDeletionOutcome.Deleted>(keep);
        Assert.Equal(25, world.Visible.Count);
        Assert.All(world.Visible, mirror => Assert.Equal(MirrorTags.FlowValue(world.FlowId), mirror.Tags[MirrorTags.FlowKey]));
        Assert.False(await world.World.ReadAsync(database => database.Flows.AnyAsync(flow => flow.Id == world.FlowId)));
        Assert.Empty(await world.World.LinksAsync(world.FlowId));
        Assert.Empty(await world.World.ReadAsync(database => database.AttentionItems.Where(attention => attention.SubjectId == world.FlowId).ToListAsync()));
    }

    // A kill at points of a removal against Google: after the first and the last delete Google accepted, and after a
    // link and the last link were removed. After the restart the removal goes on, and over both processes the only
    // deletes Google got name the flow's own mirrors: the owner's events and another flow's mirrors stay.
    [Theory]
    [InlineData(nameof(RunHook.AfterTargetWrite), 1)]
    [InlineData(nameof(RunHook.AfterTargetWrite), 5)]
    [InlineData(nameof(RunHook.AfterLinkSaved), 3)]
    [InlineData(nameof(RunHook.AfterLinkSaved), 5)]
    public async Task Delete_RemoveKilledPartWay_GoesOnAfterTheRestartAndDeletesOnlyTheFlowsOwnMirrors(string hookName, int occurrence)
    {
        // Arrange
        using var world = await MirroredAsync(count: 5);
        var mirrorIds = world.Visible.Select(mirror => mirror.Id).ToHashSet();
        var ownIds = OwnersEvents(world);
        var otherFlow = await AnotherFlowsMirrorsAsync(world);
        await DeleteAsync(world, DeletionChoice.Remove);
        var kill = ProcessKill.At(world.World, Enum.Parse<RunHook>(hookName), occurrence);

        // Act
        var requests = await world.GoogleRequestsDuringAsync(async () =>
        {
            await Assert.ThrowsAsync<ProcessKilledException>(() => RemoveMirrorsAsync(world));
            world.World.AtHook = null;
            world.World.RestartOn(kill.Copy!);
            var afterKill = await world.World.FlowAsync(world.FlowId);
            Assert.Equal((FlowState.Deleting, false), (afterKill.State, afterKill.IsDeletionStuck));
            Assert.Equal(DeletionRunEnd.Deleted, await RemoveMirrorsAsync(world));
        });

        // Assert
        Assert.Equal(ownIds.Concat(otherFlow.EventIds).Order(), world.Visible.Select(calendarEvent => calendarEvent.Id).Order());
        var deletes = requests.Where(request => request.Method == HttpMethod.Delete).Select(request => request.Address.AbsolutePath.Split('/')[^1]).ToList();
        Assert.All(deletes, id => Assert.Contains(id, mirrorIds));
        Assert.DoesNotContain(requests, request => request.Method != HttpMethod.Delete && request.Method != HttpMethod.Get);
        Assert.False(await world.World.ReadAsync(database => database.Flows.AnyAsync(flow => flow.Id == world.FlowId)));
        Assert.Equal(2, (await world.World.LinksAsync(otherFlow.FlowId)).Count);
    }

    // The stops of a removal other than the grant: the target calendar is gone, or Google's usage limit is reached. The
    // flow is stuck in Deleting, one attention item says why and how many remain, and no link is dropped for a mirror
    // that was not removed: a deleted calendar's 404 is not taken for a removed mirror.
    [Theory]
    [InlineData("targetCalendarMissing")]
    [InlineData("googleQuota")]
    public async Task Delete_RemoveStoppedByTheCalendarOrTheUsageLimit_IsStuckWithOneItemAndKeepsEveryLinkNotRemoved(string reason)
    {
        // Arrange
        using var world = await MirroredAsync(count: 3);
        await DeleteAsync(world, DeletionChoice.Remove);
        if (reason == "targetCalendarMissing")
        {
            world.Google.Delete(MirrorWorld.CalendarId);
        }
        else
        {
            world.Google.FailNext(GoogleFault.QuotaExceeded, HttpMethod.Delete);
        }

        // Act
        var end = await RemoveMirrorsAsync(world);

        // Assert
        Assert.Equal(DeletionRunEnd.Stuck, end);
        var flow = await world.World.FlowAsync(world.FlowId);
        Assert.Equal((FlowState.Deleting, true), (flow.State, flow.IsDeletionStuck));
        Assert.Equal(3, (await world.World.LinksAsync(world.FlowId)).Count);
        var item = Assert.Single(await OpenItemsAsync(world, world.FlowId));
        Assert.Equal((AttentionKinds.FlowDeletionIncomplete, reason, (int?)3, AttentionActions.RetryDeletion), (item.Kind, item.Details.Reason, item.Details.Count, item.Details.Action));
    }

    // An active flow of the mirror nodes with its events, 40 unless given, mirrored on the target calendar.
    private static async Task<MirrorWorld> MirroredAsync(int count = Mirrors)
    {
        var world = await MirrorWorld.StartAsync();
        for (var day = 1; day <= count; day++)
        {
            world.Graph.Add($"Contoso sync {day}", MirrorWorld.Today.AddDays(day).AddHours(10), TimeSpan.FromHours(1));
        }

        await world.RunExpectingAsync();
        Assert.Equal(count, world.Visible.Count);
        return world;
    }

    // Another active flow on the world's source and target, as a new flow starts from the template's nodes.
    private static async Task<Guid> ActiveFlowAsync(MirrorWorld world, string name)
    {
        var definition = FlowSeed.Definition(world.SourceId, world.TargetId);
        FlowSeed.NodeSettings(definition, "target")["calendarId"] = MirrorWorld.CalendarId;
        var flowId = await FlowSeed.FlowAsync(world.World.Application, definition, name);
        await world.World.ChangeFlowAsync(flowId, flow => flow.Enable(world.World.Clock.GetUtcNow().UtcDateTime));
        return flowId;
    }

    // Two events of the owner's own on the target calendar.
    private static List<string> OwnersEvents(MirrorWorld world) =>
    [
        world.Google.AddOwnEvent(MirrorWorld.CalendarId, "Dentist", GoogleEventTime.At(MirrorWorld.NextWeek), GoogleEventTime.At(MirrorWorld.NextWeek.AddHours(1))).Id,
        world.Google.AddOwnEvent(MirrorWorld.CalendarId, "Lunch with Robin Sample", GoogleEventTime.At(MirrorWorld.NextWeek.AddDays(1)), GoogleEventTime.At(MirrorWorld.NextWeek.AddDays(1).AddHours(1))).Id,
    ];

    // A second flow on another source that mirrors two events to the same calendar, with its links.
    private static async Task<(Guid FlowId, List<string> EventIds)> AnotherFlowsMirrorsAsync(MirrorWorld world)
    {
        var sourceId = await FlowSeed.Microsoft365Async(world.World.Application, "Northwind Traders", Connectors.Microsoft365.Microsoft365Scopes.CalendarsReadBasic);
        var flowId = await FlowSeed.FlowAsync(world.World.Application, FlowSeed.Definition(sourceId, world.TargetId), "Northwind Traders mirror");
        var ids = new List<string>();
        foreach (var sourceKey in new[] { "northwind-1", "northwind-2" })
        {
            var start = MirrorWorld.NextWeek.AddHours(ids.Count + 2);
            var id = MirrorEventId.For(flowId, sourceKey, 0);
            world.Google.AddOwnEvent(MirrorWorld.CalendarId, "Northwind Traders sync", GoogleEventTime.At(start), GoogleEventTime.At(start.AddHours(1)), MirrorTags.ForMirror(flowId, sourceKey), id);
            await using var scope = world.World.Application.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<CretFlowDbContext>().Links.Add(Link.Create(
                Guid.NewGuid(),
                flowId,
                sourceKey,
                new LinkEntry { TargetId = id, Generation = 0, ContentHash = "hash-" + sourceKey, StartUtc = start, EndUtc = start.AddHours(1) },
                MirrorMark.None,
                start));
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
            ids.Add(id);
        }

        return (flowId, [.. ids.Order()]);
    }

    // The target's grant is revoked once the given number of further removals reached Google: Google refuses the token,
    // and the token endpoint refuses the refresh for good, which sets the connection aside.
    private static void RevokeAfter(MirrorWorld world, int removals)
    {
        var before = world.Google.Requests.Count(request => request.Method == HttpMethod.Delete);
        world.Tokens.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");
        world.Google.AcceptsToken = token =>
            world.Google.Requests.Count(request => request.Method == HttpMethod.Delete) - before <= removals
            && world.Tokens.IssuedAndReceivedValues.Contains(token);
    }

    // The owner signs in to the target again: the connection is connected with a new grant, which Google accepts.
    private static async Task ReauthorizeAsync(MirrorWorld world)
    {
        await using var scope = world.World.Application.Services.CreateAsyncScope();
        var protector = scope.ServiceProvider.GetRequiredService<ICredentialProtector>();
        var connection = (await scope.ServiceProvider.GetRequiredService<IConnectionRepository>().FindAsync(world.TargetId, TestContext.Current.CancellationToken))!;
        Assert.Equal(ConnectionState.ReauthorizationRequired, connection.State);
        Assert.IsType<AuthorizationCompletion.Completed>(connection.CompleteAuthorization(
            new AuthorizationGrant
            {
                Account = new AuthorizedAccount("synthetic-account-of-fabrikam", ConnectionSeed.AccountName),
                RefreshToken = protector.Protect(CredentialKind.RefreshToken, MirrorWorld.TargetRefreshToken),
                GrantedScopes = new HashSet<string> { SyntheticAuthorizationProfile.RequiredScope },
            },
            world.World.Clock.GetUtcNow().UtcDateTime));
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        world.Google.AcceptsToken = token => world.Tokens.IssuedAndReceivedValues.Contains(token);
    }

    private static async Task<FlowDeletionOutcome> DeleteAsync(MirrorWorld world, DeletionChoice choice)
    {
        await using var scope = world.World.Application.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DeleteFlow>().ExecuteAsync(world.FlowId, choice, TestContext.Current.CancellationToken);
    }

    private static async Task<FlowDeletionOutcome> RetryAsync(MirrorWorld world)
    {
        await using var scope = world.World.Application.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DeleteFlow>().RetryAsync(world.FlowId, TestContext.Current.CancellationToken);
    }

    private static async Task<FlowDeletionOutcome> KeepRestAsync(MirrorWorld world)
    {
        await using var scope = world.World.Application.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DeleteFlow>().KeepRemainingAsync(world.FlowId, TestContext.Current.CancellationToken);
    }

    // The deletion run, with the fake clock moved while it waits for the pacer, as MirrorWorld moves it for a run.
    private static async Task<DeletionRunEnd> RemoveMirrorsAsync(MirrorWorld world)
    {
        await using var scope = world.World.Application.Services.CreateAsyncScope();
        var running = scope.ServiceProvider.GetRequiredService<DeletionRun>().ExecuteAsync(world.FlowId, TestContext.Current.CancellationToken);
        var started = TimeProvider.System.GetTimestamp();
        var requests = -1;
        while (await Task.WhenAny(running, Task.Delay(TimeSpan.FromMilliseconds(10), TestContext.Current.CancellationToken)) != running)
        {
            Assert.True(TimeProvider.System.GetElapsedTime(started) < TimeSpan.FromMinutes(3), $"The removal did not end; {world.Google.Requests.Count} Google requests.");
            var now = world.Google.Requests.Count;
            if (!world.PacerTime.AdvanceToNextDue(world.World.Clock) && now == requests)
            {
                world.PacerTime.Advance(world.World.Clock, TimeSpan.FromMilliseconds(200));
            }

            requests = now;
        }

        return await running;
    }

    private static Task<List<AttentionItem>> OpenItemsAsync(MirrorWorld world, Guid flowId) =>
        world.World.ReadAsync(database => database.AttentionItems.AsNoTracking().Where(item => item.SubjectId == flowId && item.ResolvedAt == null).ToListAsync());
}

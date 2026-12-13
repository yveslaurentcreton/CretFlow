using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Runs;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Microsoft365.Flows;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Microsoft365;

// The Microsoft 365 trigger on single events, against the fake Graph, the real executor and the recording action: the
// default calendar only (REQ-019), new events (REQ-021), cancellations and deletions (REQ-023), confirmed removal
// notices (REQ-024), the window and its re-baselines (REQ-025), and the single read for the retry set.
public sealed class TriggerEventTests
{
    private static readonly DateTime NextWeek = TriggerWorld.Today.AddDays(4).AddHours(9);

    [Fact]
    public async Task Read_EventMovedToAnotherFolderAndRenamed_KeepsItsSourceKeyAndTheActionGetsAnUpdate()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        var id = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        var linkBefore = Assert.Single(await world.World.LinksAsync(world.FlowId));
        world.Graph.MoveToFolder(id);
        world.Graph.Rename(id, "Contoso review, moved");

        // Act
        var requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded));

        // Assert
        var request = Assert.Single(requests);
        Assert.Equal(id, request.SourceKey);
        Assert.True(request.IsUpdate());
        Assert.Equal("Contoso review, moved", request.Event!.Title);
        var linkAfter = Assert.Single(await world.World.LinksAsync(world.FlowId));
        Assert.Equal((linkBefore.Id, linkBefore.TargetId), (linkAfter.Id, linkAfter.TargetId));
    }

    [Fact]
    public async Task Read_EventInASecondaryCalendar_NeverReachesTheAction()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        world.Graph.Add("Fabrikam private planning", NextWeek.AddHours(2), TimeSpan.FromHours(1), calendar: "Fabrikam");

        // Act
        var first = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded));
        world.Graph.Add("Fabrikam follow-up", NextWeek.AddDays(1), TimeSpan.FromHours(1), calendar: "Fabrikam");
        var second = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded));

        // Assert
        Assert.Equal(["Contoso review"], first.Select(request => request.Event!.Title));
        Assert.Empty(second);
    }

    [Fact]
    public async Task Read_NewInvitationForNextWeek_ReachesTheActionAtTheNextRun()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        var id = world.Graph.Add("Northwind Traders kick-off", NextWeek, TimeSpan.FromHours(1), new FakeEventDetails { Response = "notResponded", ResponseRequested = true });

        // Act
        var requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded));

        // Assert
        var request = Assert.Single(requests);
        Assert.Equal(id, request.SourceKey);
        Assert.True(request.IsCreation());
        Assert.Equal(NextWeek, request.Event!.Start.Utc);
        Assert.Equal(MirrorMark.Unanswered, request.Event.Mark);
    }

    [Fact]
    public async Task Read_NewEventOutsideTheWindow_ReachesNoActionUntilAReBaselineWhoseWindowHoldsIt()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        var id = world.Graph.Add("Contoso annual planning", TriggerWorld.Today.AddDays(125).AddHours(9), TimeSpan.FromHours(2));

        // Act
        var ordinary = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded));
        var sameDayRebaseline = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded, RunReason.Rebaseline));
        await world.AdvanceAsync(TimeSpan.FromDays(6));
        var laterRebaseline = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded));

        // Assert
        Assert.Empty(ordinary);
        Assert.Empty(sameDayRebaseline);
        Assert.Equal([id], laterRebaseline.Select(request => request.SourceKey));
    }

    [Fact]
    public async Task Read_CancelledMeetingStillOnTheCalendarAndDeletedAppointment_EachGiveOneConfirmedRemoval()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        var cancelled = world.Graph.Add("Fabrikam status meeting", NextWeek, TimeSpan.FromHours(1));
        var deleted = world.Graph.Add("Contoso dentist", NextWeek.AddDays(1), TimeSpan.FromHours(1), new FakeEventDetails { IsOrganizer = true });
        var kept = world.Graph.Add("Contoso review", NextWeek.AddDays(2), TimeSpan.FromHours(1));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        world.Graph.Cancel(cancelled);
        world.Graph.Delete(deleted);

        // Act
        var requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded));

        // Assert
        Assert.Equal([cancelled, deleted], requests.Select(request => request.SourceKey).Order(StringComparer.Ordinal));
        Assert.All(requests, request => Assert.True(request.IsRemoval()));
        Assert.Equal([kept], await world.ActiveLinkKeysAsync());
    }

    [Fact]
    public async Task Read_MeetingMovedTo200DaysAhead_IsConfirmedByAReadAndBecomesAnUpdateAtTheNewDate()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        var id = world.Graph.Add("Contoso steering group", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        var newStart = NextWeek.AddDays(200);
        world.Graph.Move(id, newStart);

        // Act
        IReadOnlyList<ApplyRequest> requests = [];
        var graphRequests = await world.GraphRequestsDuringAsync(async () => requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded)));

        // Assert
        Assert.Single(graphRequests, request => request.Call == GraphCall.Event && request.Address.AbsolutePath.EndsWith(id, StringComparison.Ordinal));
        var request = Assert.Single(requests);
        Assert.True(request.IsUpdate());
        Assert.Equal(newStart, request.Event!.Start.Utc);
        Assert.Equal([id], await world.ActiveLinkKeysAsync());
    }

    [Fact]
    public async Task Read_ConfirmationAnswered503_IsUnreadableAndLandsInTheRetrySetNotAsARemoval()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        var id = world.Graph.Add("Contoso steering group", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        world.Graph.Delete(id);
        world.Graph.FailNext(GraphFault.ServiceUnavailable(), GraphCall.Event, times: TriggerWorld.HandlerAttempts);

        // Act
        var requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.FailedItems));

        // Assert
        Assert.Empty(requests);
        Assert.Equal([id], await world.ActiveLinkKeysAsync());
        var retry = Assert.Single(await world.World.RetryItemsAsync(world.FlowId));
        Assert.Equal((id, RetryOperation.Read, "graph.unavailable"), (retry.SourceKey, retry.Operation, retry.LastErrorCode));
    }

    [Fact]
    public async Task Read_RemovalNoticeForAnIdWithoutALink_MakesNoConfirmationReadAndReachesNoAction()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        var id = world.Graph.Add("Contoso offsite", TriggerWorld.Today.AddDays(150), TimeSpan.FromHours(3));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        world.Graph.Move(id, TriggerWorld.Today.AddDays(160));

        // Act
        IReadOnlyList<ApplyRequest> requests = [];
        var graphRequests = await world.GraphRequestsDuringAsync(async () => requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded)));

        // Assert
        Assert.Empty(requests);
        Assert.DoesNotContain(graphRequests, request => request.Call == GraphCall.Event);
        Assert.Single(graphRequests, request => request.Call == GraphCall.Delta);
    }

    [Fact]
    public async Task Read_SingleEventListedWithoutItsDetails_IsReadInFullBeforeItIsPassedOnAndNoSeriesMasterReachesTheAction()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        world.Graph.ListsSinglesWithoutDetails = true;
        var single = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1), new FakeEventDetails { Location = "Contoso office" });
        var series = world.Graph.AddSeries("Fabrikam weekly", NextWeek.AddHours(3), TimeSpan.FromHours(1), count: 3);

        // Act
        IReadOnlyList<ApplyRequest> requests = [];
        var graphRequests = await world.GraphRequestsDuringAsync(async () => requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded)));

        // Assert
        Assert.Single(graphRequests, request => request.Call == GraphCall.Event && request.Address.AbsolutePath.EndsWith(single, StringComparison.Ordinal));
        var singleRequest = Assert.Single(requests, request => request.SourceKey == single);
        Assert.Equal(("Contoso review", "Contoso office"), (singleRequest.Event!.Title, singleRequest.Event.Location));
        Assert.DoesNotContain(requests, request => request.SourceKey == series);
        Assert.Equal(4, requests.Count);
    }

    [Fact]
    public async Task Read_SingleEventListedWithoutItsDetailsWhoseReadAnswers404_IsUnreadableAndRemovesNothing()
    {
        // Arrange
        // A 404 right after the delta listed the event may be a delay inside Graph, not a deletion: the item stays owed.
        using var world = await TriggerWorld.StartAsync();
        world.Graph.ListsSinglesWithoutDetails = true;
        var linked = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        world.Graph.Rename(linked, "Contoso review, moved");
        var added = world.Graph.Add("Fabrikam workshop", NextWeek.AddDays(1), TimeSpan.FromHours(2));
        world.Graph.FailNext(GraphFault.NotFound, GraphCall.Event, times: 2);

        // Act
        var requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.FailedItems));

        // Assert
        Assert.Empty(requests);
        Assert.Equal([linked], await world.ActiveLinkKeysAsync());
        var retries = await world.World.RetryItemsAsync(world.FlowId);
        Assert.Equal(new[] { added, linked }.Order(StringComparer.Ordinal), retries.Select(retry => retry.SourceKey).Order(StringComparer.Ordinal));
        Assert.All(retries, retry => Assert.Equal((RetryOperation.Read, "graph.404"), (retry.Operation, retry.LastErrorCode)));
    }

    [Fact]
    public async Task Rebaseline_EventBeyondTheWindow_AppearsAfterTheReBaselineSixDaysLater()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        var id = world.Graph.Add("Contoso annual planning", TriggerWorld.Today.AddDays(125).AddHours(9), TimeSpan.FromHours(2));
        var first = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded));
        await world.AdvanceAsync(TimeSpan.FromDays(6));

        // Act
        Run? run = null;
        var requests = await world.ActionRequestsDuringAsync(async () => run = await world.RunExpectingAsync(RunOutcome.Succeeded));

        // Assert
        Assert.Empty(first);
        Assert.Equal(RunReason.Rebaseline, run!.Reason);
        Assert.Equal([id], requests.Select(request => request.SourceKey));
    }

    [Fact]
    public async Task Rebaseline_AfterThreeDaysOfDowntime_TheFirstRunIsASnapshotAndLinksEveryEventInTheWindow()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        var before = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        await world.AdvanceAsync(TimeSpan.FromDays(3));
        var today = TriggerWorld.Today.AddDays(3);
        var workshop = world.Graph.Add("Fabrikam workshop", NextWeek.AddDays(3), TimeSpan.FromHours(4));
        var nearTheEdge = world.Graph.Add("Northwind Traders call", today.AddDays(119).AddHours(9), TimeSpan.FromHours(1));
        var series = world.Graph.AddSeries("Contoso weekly", NextWeek.AddHours(2), TimeSpan.FromMinutes(30), count: 3);
        world.Graph.Add("Northwind Traders far ahead", today.AddDays(121).AddHours(9), TimeSpan.FromHours(1));

        // Act
        Run? run = null;
        var graphRequests = await world.GraphRequestsDuringAsync(async () => run = await world.RunExpectingAsync(RunOutcome.Succeeded));

        // Assert
        Assert.Equal(RunReason.Rebaseline, run!.Reason);
        Assert.Contains(graphRequests, TriggerWorld.StartsRound);
        Assert.DoesNotContain(graphRequests, TriggerWorld.Follows);
        string[] expected = [before, workshop, nearTheEdge, .. world.Graph.OccurrenceIds(series, today.AddDays(-7), today.AddDays(120))];
        Assert.Equal(expected.Order(StringComparer.Ordinal), (await world.ActiveLinkKeysAsync()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ReadOne_FoundCancelledDeletedSeriesMasterOrUnavailable_IsAnUpsertARemovalOrUnreadable()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        var found = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        var deleted = world.Graph.Add("Fabrikam lunch", NextWeek.AddDays(1), TimeSpan.FromHours(1));
        world.Graph.Delete(deleted);
        var cancelled = world.Graph.Add("Fabrikam status meeting", NextWeek.AddDays(2), TimeSpan.FromHours(1));
        world.Graph.Cancel(cancelled);
        var master = world.Graph.AddSeries("Fabrikam weekly", NextWeek.AddDays(3), TimeSpan.FromHours(1), count: 3);
        await using var scope = world.World.Application.Services.CreateAsyncScope();
        var trigger = scope.ServiceProvider.GetServices<INodeType>().OfType<Microsoft365CalendarChangesNodeType>().Single();
        var context = new NodeRunContext(
            world.FlowId,
            scope.ServiceProvider.GetRequiredService<Connectors.Authorization.IAccessTokenSource>(),
            world.World.Clock,
            scope.ServiceProvider.GetRequiredService<ILinkRepository>(),
            new RunProgress(),
            TestContext.Current.CancellationToken);
        var cancellation = TestContext.Current.CancellationToken;

        // Act
        var upsert = await trigger.ReadOneAsync(world.ConnectionId, found, context, cancellation);
        var removal = await trigger.ReadOneAsync(world.ConnectionId, deleted, context, cancellation);
        var cancelledRead = await trigger.ReadOneAsync(world.ConnectionId, cancelled, context, cancellation);
        var masterRead = await trigger.ReadOneAsync(world.ConnectionId, master, context, cancellation);
        world.Graph.FailNext(GraphFault.ServiceUnavailable(), GraphCall.Event, times: TriggerWorld.HandlerAttempts);
        var unreadable = await trigger.ReadOneAsync(world.ConnectionId, found, context, cancellation);

        // Assert
        Assert.Equal("Contoso review", Assert.IsType<SourceUpsert>(upsert).Event.Subject);
        Assert.Equal(new SourceRemoval(deleted), removal);
        Assert.Equal(new SourceRemoval(cancelled), cancelledRead);
        Assert.Equal(new SourceRemoval(master), masterRead);
        Assert.Equal(new SourceUnreadable(found, "graph.unavailable"), unreadable);
    }
}

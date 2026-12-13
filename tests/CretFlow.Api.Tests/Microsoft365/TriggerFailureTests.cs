using System.Net;
using System.Text.Json.Nodes;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Runs;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Tests.Microsoft365;

// What the Microsoft 365 trigger does when Graph or the token source does not answer as hoped: a refused new round, a
// rejected delta state (REQ-026), a cursor of other settings, links kept byte for byte, 401 and a refresh that fails
// for good, throttling against the run's budget (REQ-045), unavailable and forbidden series, one request per mailbox
// (REQ-046), and the crash points 1 and 4 of the delivery semantics. No error ever becomes a removal.
public sealed class TriggerFailureTests
{
    private static readonly DateTime NextWeek = TriggerWorld.Today.AddDays(4).AddHours(9);

    [Fact]
    public async Task NewRound_Refused400_FailsTheRunWithTheCodeKeepsTheCursorAndStartsNoSecondRound()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        world.Graph.FailNext(GraphFault.BadRequest, GraphCall.Delta);

        // Act
        Run? run = null;
        var graphRequests = await world.GraphRequestsDuringAsync(async () => run = await world.RunExpectingAsync(RunOutcome.Failed));

        // Assert
        Assert.Equal("graph.400.ErrorInvalidRequest", run!.Note);
        Assert.Null(await world.CursorAsync());
        Assert.Single(graphRequests);
        Assert.Empty(world.Target.Requests);
    }

    [Fact]
    public async Task NewRound_Answered408AfterTheRetries_FailsAsUnavailableWithoutASnapshotRead()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        var cursor = await world.CursorAsync();
        world.Graph.FailNext(GraphFault.RequestTimeout, GraphCall.Delta, times: TriggerWorld.HandlerAttempts);
        var rebaselineRequests = await world.GraphRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Failed, RunReason.Rebaseline));
        world.Graph.FailNext(GraphFault.RequestTimeout, GraphCall.Delta, times: TriggerWorld.HandlerAttempts);

        // Act
        Run? run = null;
        var ordinaryRequests = await world.GraphRequestsDuringAsync(async () => run = await world.RunExpectingAsync(RunOutcome.Failed));

        // Assert
        Assert.Equal(TriggerWorld.HandlerAttempts, rebaselineRequests.Count);
        Assert.All(rebaselineRequests, request => Assert.True(TriggerWorld.StartsRound(request)));
        Assert.Equal(TriggerWorld.HandlerAttempts, ordinaryRequests.Count);
        Assert.All(ordinaryRequests, request => Assert.True(TriggerWorld.Follows(request)));
        Assert.Equal(("graph.unavailable", RunReason.Schedule), (run!.Note, run.Reason));
        Assert.Equal(cursor, await world.CursorAsync());
    }

    [Theory]
    [InlineData("Gone")]
    [InlineData("SyncStateNotFound")]
    public async Task StoredDeltaLink_Rejected_LeadsToASnapshotInTheSameRunWithoutARemovalAndRecordsDeltaRejected(string fault)
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        var kept = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        var changed = world.Graph.Add("Fabrikam workshop", NextWeek.AddDays(1), TimeSpan.FromHours(2));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        world.Graph.Rename(changed, "Fabrikam workshop, second day");
        world.Graph.FailNext(new GraphFault(Enum.Parse<GraphFaultKind>(fault)), GraphCall.Delta);

        // Act
        Run? run = null;
        IReadOnlyList<ApplyRequest> requests = [];
        var graphRequests = await world.GraphRequestsDuringAsync(async () => requests = await world.ActionRequestsDuringAsync(async () => run = await world.RunExpectingAsync(RunOutcome.Succeeded)));

        // Assert
        Assert.True(TriggerWorld.Follows(graphRequests[0]));
        Assert.True(TriggerWorld.StartsRound(graphRequests[1]));
        Assert.Equal((RunReason.Rebaseline, "deltaRejected"), (run!.Reason, run.Note));
        var request = Assert.Single(requests);
        Assert.Equal((changed, "Fabrikam workshop, second day"), (request.SourceKey, request.Event?.Title));
        Assert.Equal([kept, changed], (await world.ActiveLinkKeysAsync()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoredCursor_WindowNoLongerFitsTheSettings_TheNextRunStartsANewBaseline()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        var savedDuringTheRun = false;
        world.Graph.WhileInFlight = async (request, _) =>
        {
            if (!savedDuringTheRun && request.Call == GraphCall.Delta)
            {
                // The owner saves a shorter window while the first run reads the old one.
                savedDuringTheRun = true;
                var shorter = FlowDefinition.FromJson(TriggerWorld.Definition(world.ConnectionId, daysBack: 7, daysAhead: 60).ToJsonString());
                await world.World.ChangeFlowAsync(world.FlowId, _ => { }, (flows, flow) => flows.AddVersion(flow.SaveDefinition(shorter, RunWorld.Start.UtcDateTime)!));
            }
        };
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        world.Graph.WhileInFlight = null;
        var oldCursor = JsonNode.Parse((await world.CursorAsync())!)!;

        // Act
        Run? run = null;
        var graphRequests = await world.GraphRequestsDuringAsync(async () => run = await world.RunExpectingAsync(RunOutcome.Succeeded));

        // Assert
        Assert.True(savedDuringTheRun);
        Assert.Equal(TriggerWorld.Today.AddDays(120), (DateTime)oldCursor["windowEndUtc"]!);
        Assert.Equal(RunReason.Rebaseline, run!.Reason);
        Assert.True(TriggerWorld.StartsRound(Assert.Single(graphRequests, request => request.Call == GraphCall.Delta)));
        var newCursor = JsonNode.Parse((await world.CursorAsync())!)!;
        Assert.Equal(TriggerWorld.Today.AddDays(60), (DateTime)newCursor["windowEndUtc"]!);
    }

    [Fact]
    public async Task StoredDeltaLink_WithEscapes_IsFollowedByteForByteAfterARestart()
    {
        // Arrange
        const string Escapes = "%2B%2F%3D%7E+tail";
        using var world = await TriggerWorld.StartAsync();
        world.Graph.DeltaTokenDecoration = Escapes;
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        var kill = ProcessKill.At(world.World, RunHook.AfterCursorSaved);
        await Assert.ThrowsAsync<ProcessKilledException>(() => world.RunAsync());
        world.World.AtHook = null;
        world.World.RestartOn(kill.Copy!);
        var stored = await world.DeltaLinkAsync();
        var added = world.Graph.Add("Fabrikam workshop", NextWeek.AddDays(1), TimeSpan.FromHours(2));

        // Act
        Run? run = null;
        IReadOnlyList<ApplyRequest> requests = [];
        var graphRequests = await world.GraphRequestsDuringAsync(async () => requests = await world.ActionRequestsDuringAsync(async () => run = await world.RunExpectingAsync(RunOutcome.Succeeded)));

        // Assert
        Assert.EndsWith(Escapes, stored, StringComparison.Ordinal);
        var follow = Assert.Single(graphRequests);
        Assert.Equal(stored, follow.Address.OriginalString);
        Assert.Equal(200, follow.Status);
        Assert.Equal((RunReason.Schedule, (string?)null), (run!.Reason, run.Note));
        Assert.Equal([added], requests.Select(request => request.SourceKey));
    }

    [Fact]
    public async Task StoredDeltaLink_TheClientRefusesToFollow_LeadsToANewRound()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        var cursor = JsonNode.Parse((await world.CursorAsync())!)!.AsObject();
        cursor["deltaLink"] = "https://graph.contoso.example/v1.0/me/calendarView/delta?$deltatoken=synthetic-token";
        await world.World.ChangeFlowAsync(world.FlowId, flow => flow.MoveCursor(cursor.ToJsonString(), null, null));

        // Act
        Run? run = null;
        var graphRequests = await world.GraphRequestsDuringAsync(async () => run = await world.RunExpectingAsync(RunOutcome.Succeeded));

        // Assert
        Assert.True(TriggerWorld.StartsRound(Assert.Single(graphRequests)));
        Assert.Equal((RunReason.Rebaseline, "deltaRejected"), (run!.Reason, run.Note));
        Assert.StartsWith(FakeGraphCalendar.BaseUrl, await world.DeltaLinkAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeltaLink_401AndARefreshThatFailsForGood_AsksOneFreshTokenAndPausesTheFlowWithoutASnapshot()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        var cursor = await world.CursorAsync();
        var tokenRequests = world.Tokens.RequestCount;
        world.Graph.FailNext(GraphFault.Unauthorized, GraphCall.Delta);
        world.Tokens.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");

        // Act
        var graphRequests = await world.GraphRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Paused));

        // Assert
        Assert.Equal(tokenRequests + 1, world.Tokens.RequestCount);
        Assert.True(TriggerWorld.Follows(Assert.Single(graphRequests)));
        var flow = await world.World.FlowAsync(world.FlowId);
        Assert.Equal((FlowState.Paused, (PauseReason?)PauseReason.SourceReauthorization, cursor), (flow.State, flow.PauseReason, flow.CursorJson));
    }

    [Fact]
    public async Task DeltaLink_401ThenAFreshToken_RepeatsTheRequestWithIt()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        var tokenRequests = world.Tokens.RequestCount;
        world.Graph.FailNext(GraphFault.Unauthorized, GraphCall.Delta);

        // Act
        var graphRequests = await world.GraphRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded));

        // Assert
        Assert.Equal(tokenRequests + 1, world.Tokens.RequestCount);
        Assert.Equal([401, 200], graphRequests.Select(request => request.Status));
        Assert.All(graphRequests, request => Assert.True(TriggerWorld.Follows(request)));
    }

    [Fact]
    public async Task DeltaLink_401AgainWithTheFreshToken_FailsTheRunAfterOneRefreshWithoutAPause()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        var cursor = await world.CursorAsync();
        var tokenRequests = world.Tokens.RequestCount;
        world.Graph.FailNext(GraphFault.Unauthorized, GraphCall.Delta, times: 3);

        // Act
        Run? run = null;
        var graphRequests = await world.GraphRequestsDuringAsync(async () => run = await world.RunExpectingAsync(RunOutcome.Failed));

        // Assert
        Assert.Equal(tokenRequests + 1, world.Tokens.RequestCount);
        Assert.Equal([401, 401], graphRequests.Select(request => request.Status));
        Assert.Equal("graph.401", run!.Note);
        var flow = await world.World.FlowAsync(world.FlowId);
        Assert.Equal((FlowState.Active, cursor), (flow.State, flow.CursorJson));
    }

    [Fact]
    public async Task Throttled_RetryAfterLongerThanTheBudget_StopsWithoutWaitingAndKeepsTheCursor()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        var cursor = await world.CursorAsync();
        world.Graph.Add("Fabrikam workshop", NextWeek.AddDays(1), TimeSpan.FromHours(2));
        world.Graph.FailNext(GraphFault.Throttled(TimeSpan.FromMinutes(10)), GraphCall.Delta);
        var before = world.World.Clock.GetUtcNow();

        // Act
        var requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Throttled));

        // Assert
        Assert.Empty(requests);
        Assert.Equal(before + TimeSpan.FromSeconds(1), world.World.Clock.GetUtcNow());
        var flow = await world.World.FlowAsync(world.FlowId);
        Assert.Equal((FlowState.Active, cursor), (flow.State, flow.CursorJson));
    }

    [Fact]
    public async Task Throttled_RetryAfter30Seconds_TheNextRequestComesAfterAtLeast30SecondsAndNoItemFails()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        var added = world.Graph.Add("Fabrikam workshop", NextWeek.AddDays(1), TimeSpan.FromHours(2));
        world.Graph.FailNext(GraphFault.Throttled(TimeSpan.FromSeconds(30)), GraphCall.Delta);
        var before = world.Graph.Requests.Count;

        // Act
        var running = world.RunAsync();
        while (!running.IsCompleted)
        {
            // The fake clock moves only when the test moves it; a second at a time until the run is done.
            world.World.Clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(TimeSpan.FromMilliseconds(10), TestContext.Current.CancellationToken);
        }

        // Assert
        Assert.Equal(RunOutcome.Succeeded, Assert.IsType<RunExecution.Finished>(await running).Outcome);
        var graphRequests = world.Graph.Requests.Skip(before).ToList();
        Assert.Equal([429, 200], graphRequests.Select(request => request.Status));
        Assert.True(graphRequests[1].At - graphRequests[0].At >= TimeSpan.FromSeconds(30));
        Assert.Equal([added], world.Target.Requests.Skip(1).Select(request => request.SourceKey));
        Assert.Empty(await world.World.RetryItemsAsync(world.FlowId));
    }

    [Fact]
    public async Task SeriesRead_Answered503AfterTheRetries_FailsTheRunWithTheCursorUnchangedAndTheNextRunDeliversTheSameItems()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        var series = world.Graph.AddSeries("Fabrikam weekly", NextWeek, TimeSpan.FromHours(1), count: 4);
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        var cursor = await world.CursorAsync();
        world.Graph.Rename(series, "Fabrikam weekly review");
        world.Graph.FailNext(GraphFault.ServiceUnavailable(), GraphCall.Instances, times: TriggerWorld.HandlerAttempts);

        // Act
        Run? failed = null;
        var duringFailure = await world.ActionRequestsDuringAsync(async () => failed = await world.RunExpectingAsync(RunOutcome.Failed));
        var cursorAfterFailure = await world.CursorAsync();
        var next = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded));

        // Assert
        Assert.Empty(duringFailure);
        Assert.Equal("graph.unavailable", failed!.Note);
        Assert.Equal(cursor, cursorAfterFailure);
        Assert.Equal(world.Graph.OccurrenceIds(series, TriggerWorld.Today.AddDays(-7), TriggerWorld.Today.AddDays(120)).Order(StringComparer.Ordinal), next.Select(request => request.SourceKey).Order(StringComparer.Ordinal));
        Assert.All(next, request => Assert.Equal("Fabrikam weekly review", request.Event!.Title));
    }

    [Fact]
    public async Task SeriesRead_Answered403_PutsEveryLinkedOccurrenceInTheRetrySetAndAppliesTheRest()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        var series = world.Graph.AddSeries("Fabrikam weekly", NextWeek, TimeSpan.FromHours(1), count: 4);
        var single = world.Graph.Add("Contoso review", NextWeek.AddHours(3), TimeSpan.FromHours(1));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        var linked = await world.ActiveLinkKeysAsync(series);
        world.Graph.Rename(series, "Fabrikam weekly review");
        world.Graph.Rename(single, "Contoso review, moved");
        world.Graph.FailNext(GraphFault.Forbidden, GraphCall.Instances);

        // Act
        var requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.FailedItems));

        // Assert
        Assert.Equal([single], requests.Select(request => request.SourceKey));
        var retries = await world.World.RetryItemsAsync(world.FlowId);
        Assert.Equal(linked.Order(StringComparer.Ordinal), retries.Select(retry => retry.SourceKey).Order(StringComparer.Ordinal));
        Assert.All(retries, retry => Assert.Equal((RetryOperation.Read, "graph.403.ErrorAccessDenied"), (retry.Operation, retry.LastErrorCode)));
        Assert.Equal(linked.Append(single).Order(StringComparer.Ordinal), (await world.ActiveLinkKeysAsync()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Requests_ReBaselinePagesAndConfirmations_KeepAtMostOneRequestInFlightForTheMailbox()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        var ids = Enumerable.Range(0, 150).Select(number => world.Graph.Add($"Contoso review {number:000}", NextWeek.AddHours(number), TimeSpan.FromMinutes(30))).ToList();
        world.Graph.AddSeries("Fabrikam weekly", NextWeek, TimeSpan.FromHours(1), count: 4);
        world.Graph.WhileInFlight = (_, cancellationToken) => Task.Delay(TimeSpan.FromMilliseconds(2), cancellationToken);
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        foreach (var id in ids.Take(3))
        {
            world.Graph.Move(id, NextWeek.AddDays(200));
        }

        // Act
        var graphRequests = await world.GraphRequestsDuringAsync(async () =>
        {
            await world.RunExpectingAsync(RunOutcome.Succeeded);
            await world.RunExpectingAsync(RunOutcome.Succeeded, RunReason.Rebaseline);
        });

        // Assert
        Assert.Equal(3, graphRequests.Count(request => request.Call == GraphCall.Event));
        Assert.True(graphRequests.Count(TriggerWorld.Follows) >= 2);
        Assert.Equal(1, world.Graph.HighestInFlight());
    }

    [Fact]
    public async Task Failures_OfEveryKind_LeaveNoSubjectLocationPersonBodyOrLinkInALogLineARunNoteOrAnErrorCode()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        world.Graph.ListsSinglesWithoutDetails = true;
        var details = new FakeEventDetails { Location = "Fabrikam tower", OrganizerName = "Alex Example", BodyContent = "<p>Northwind agenda</p>" };
        var confirmed = world.Graph.Add("Contoso secret review", NextWeek, TimeSpan.FromHours(1), details);
        var series = world.Graph.AddSeries("Contoso secret weekly", NextWeek.AddHours(3), TimeSpan.FromHours(1), count: 4, details: details);
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        var deltaToken = new Uri(await world.DeltaLinkAsync()).Query;
        world.Graph.Delete(confirmed);
        world.Graph.Rename(series, "Contoso secret weekly, moved");
        world.Graph.Add("Contoso secret lunch", NextWeek.AddDays(1), TimeSpan.FromHours(1), details);
        world.Graph.FailNext(GraphFault.ServiceUnavailable(), GraphCall.Event, times: TriggerWorld.HandlerAttempts);
        world.Graph.FailNext(GraphFault.NotFound, GraphCall.Event);
        world.Graph.FailNext(GraphFault.Forbidden, GraphCall.Instances);

        // Act
        await world.RunExpectingAsync(RunOutcome.FailedItems);
        world.Graph.FailNext(GraphFault.Gone, GraphCall.Delta);
        world.Graph.FailNext(GraphFault.Throttled(TimeSpan.FromHours(1)), GraphCall.Delta);
        await world.RunExpectingAsync(RunOutcome.Throttled);
        world.Graph.FailNext(GraphFault.ServiceUnavailable(), GraphCall.Delta, times: TriggerWorld.HandlerAttempts);
        await world.RunExpectingAsync(RunOutcome.Failed);

        // Assert
        string[] personal = ["secret", "Fabrikam tower", "Alex Example", "Robin Sample", "Attendee", "Northwind", deltaToken];
        var logs = world.World.Application.Logs.Entries;
        Assert.Contains(logs, entry => entry.Message.Contains("Graph", StringComparison.Ordinal));
        var texts = logs.Select(entry => entry.Message)
            .Concat(logs.Where(entry => entry.Exception is not null).Select(entry => entry.Exception!.ToString()))
            .Concat((await world.World.RunsAsync(world.FlowId)).Select(run => run.Note ?? ""))
            .Concat((await world.World.RetryItemsAsync(world.FlowId)).Select(retry => retry.LastErrorCode));
        Assert.All(texts, text => Assert.All(personal, value => Assert.DoesNotContain(value, text, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task CrashPoint1_KilledAfterTheBatchWasRead_TheRestartReadsTheSameBatchFromTheOldCursor()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        var first = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        var second = world.Graph.Add("Fabrikam workshop", NextWeek.AddDays(1), TimeSpan.FromHours(2));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        var cursor = await world.DeltaLinkAsync();
        world.Graph.Rename(first, "Contoso review, second round");
        world.Graph.Delete(second);
        var kill = ProcessKill.At(world.World, RunHook.AfterBatchRead);
        var killedRequests = await world.GraphRequestsDuringAsync(() => Assert.ThrowsAsync<ProcessKilledException>(() => world.RunAsync()));
        world.World.AtHook = null;
        world.World.RestartOn(kill.Copy!);

        // Act
        IReadOnlyList<ApplyRequest> requests = [];
        var graphRequests = await world.GraphRequestsDuringAsync(async () => requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded)));

        // Assert
        Assert.Equal(cursor, killedRequests.Single(TriggerWorld.Follows).Address.OriginalString);
        Assert.Equal(cursor, graphRequests.Single(TriggerWorld.Follows).Address.OriginalString);
        Assert.Equal([(first, false), (second, true)], requests.Select(request => (request.SourceKey, request.IsRemoval())).OrderBy(item => item.SourceKey, StringComparer.Ordinal));
    }

    [Fact]
    public async Task CrashPoint4_KilledRightAfterTheCursorWasSaved_TheRestartReplaysNothing()
    {
        // Arrange
        using var world = await TriggerWorld.StartAsync();
        var first = world.Graph.Add("Contoso review", NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync(RunOutcome.Succeeded);
        world.Graph.Rename(first, "Contoso review, second round");
        var kill = ProcessKill.At(world.World, RunHook.AfterCursorSaved);
        var killed = await world.ActionRequestsDuringAsync(() => Assert.ThrowsAsync<ProcessKilledException>(() => world.RunAsync()));
        world.World.AtHook = null;
        world.World.RestartOn(kill.Copy!);
        var cursor = await world.DeltaLinkAsync();

        // Act
        IReadOnlyList<ApplyRequest> requests = [];
        var graphRequests = await world.GraphRequestsDuringAsync(async () => requests = await world.ActionRequestsDuringAsync(() => world.RunExpectingAsync(RunOutcome.Succeeded)));

        // Assert
        Assert.Equal([first], killed.Select(request => request.SourceKey));
        Assert.Empty(requests);
        Assert.Equal(cursor, graphRequests.Single(TriggerWorld.Follows).Address.OriginalString);
    }
}

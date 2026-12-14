using System.Net;
using CretFlow.Api.Attention;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Runs;

// The pauses of S-046 with the synthetic nodes over real connections and the fake token endpoint: before anything is
// read, the run asks the token source for both connections (REQ-010); a connection that needs re-authorization pauses
// the flow for its side without a provider request, and the scheduler resumes the flow once the connection is connected
// again (REQ-011). A definition that cannot run pauses with one attention item, and so does a missing target calendar
// (REQ-014, REQ-048).
public sealed class ConnectionPauseTests : IDisposable
{
    private const string SourceRefreshToken = "synthetic-refresh-token-source";
    private const string TargetRefreshToken = "synthetic-refresh-token-target";
    private const string SourceSecret = "synthetic-client-secret-source";
    private const string TargetSecret = "synthetic-client-secret-target";

    private readonly FakeTokenEndpoint _tokens = new();
    private readonly RunWorld _world;
    private Guid? _targetId;

    public ConnectionPauseTests()
    {
        _world = new RunWorld(application => application.WithTokenEndpoint(_tokens));
        _tokens.KnowRefreshToken(SourceRefreshToken, "client-of-contoso", SourceSecret, [SyntheticAuthorizationProfile.RequiredScope]);
        _tokens.KnowRefreshToken(TargetRefreshToken, "client-of-fabrikam", TargetSecret, [SyntheticAuthorizationProfile.RequiredScope]);
    }

    public void Dispose() => _world.Dispose();

    // REQ-010, first scenario, the flow half: the refresh before the run fails for good.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_GrantRevoked_PausesForItsSideBeforeAnythingIsReadOrWritten(bool source)
    {
        // Arrange
        var expected = source ? PauseReason.SourceReauthorization : PauseReason.TargetReauthorization;
        var (flowId, sourceId, targetId) = await FlowAsync();
        if (!source)
        {
            Assert.IsType<AccessTokenResult.Issued>(await TokenAsync(sourceId));
        }

        _tokens.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.Paused, result.Outcome);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Paused, (PauseReason?)expected, (string?)null), (flow.State, flow.PauseReason, flow.CursorJson));
        Assert.Empty(_world.Source.Reads);
        Assert.Empty(_world.Target.Requests);
        var connection = await ConnectionAsync(source ? sourceId : targetId);
        Assert.Equal(ConnectionState.ReauthorizationRequired, connection.State);
        var item = Assert.Single(await OpenItemsAsync());
        Assert.Equal((AttentionKinds.ConnectionReauthorizationRequired, connection.Id, AttentionActions.Reauthorize), (item.Kind, item.SubjectId, item.Details.Action));
        Assert.Equal(RunValues.Name(expected), Assert.Single(await _world.RunsAsync(flowId)).Note);
    }

    // A connection that was never authorized, or is not there, pauses like one that needs re-authorization.
    [Fact]
    public async Task Run_TargetConnectionNotConnected_PausesForTheTarget()
    {
        // Arrange
        var (flowId, _, _) = await FlowAsync(targetId: Guid.NewGuid());

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.Paused, result.Outcome);
        Assert.Equal(PauseReason.TargetReauthorization, (await _world.FlowAsync(flowId)).PauseReason);
        Assert.Empty(_world.Source.Reads);
    }

    // S-046's sixth criterion: a token endpoint that answers 503 beyond the retries fails the run, and nothing pauses.
    [Fact]
    public async Task Run_TokenEndpointUnavailable_FailsTheRunKeepsTheCursorAndTheFlowActiveAndDueAtItsInterval()
    {
        // Arrange
        var (flowId, _, _) = await FlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));
        await _world.RunAsync(flowId);
        _world.Clock.Advance(TimeSpan.FromHours(2));
        for (var answer = 0; answer < 4; answer++)
        {
            _tokens.AnswerNext(HttpStatusCode.ServiceUnavailable);
        }

        var readsBefore = _world.Source.Reads.Count;

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.Failed, result.Outcome);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Active, "cursor-1"), (flow.State, flow.CursorJson));
        Assert.InRange(flow.NextDueAt!.Value, flow.LastRunAt!.Value.AddMinutes(1.5), flow.LastRunAt!.Value.AddMinutes(2.5));
        Assert.Equal(readsBefore, _world.Source.Reads.Count);
        Assert.Equal(ConnectionsStep.TokenUnavailable, (await _world.RunsAsync(flowId)).Single(run => run.Id == result.RunId).Note);
        Assert.Empty(await OpenItemsAsync());
    }

    // REQ-010, second and third scenarios, and REQ-011, first scenario, the flow half: an hour of checks makes no token
    // request and no run; the cursor, links and retry items stay; the connection back resumes the flow at the next check,
    // due at once.
    [Fact]
    public async Task Scheduler_PausedForTheTargetUntilReauthorized_RequestsNothingKeepsEverythingAndResumesOnceConnected()
    {
        // Arrange
        var (flowId, sourceId, targetId) = await FlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)), SyntheticSource.Upsert("event-2", "Fabrikam review", RunWorld.At(15, 10)));
        _world.Source.ReadOne = key => SyntheticSource.Upsert(key, "Fabrikam review", RunWorld.At(15, 10));
        _world.Target.Script = (request, _) => Task.FromResult<ApplyOutcome?>(request.SourceKey == "event-2" ? new ApplyOutcome.Failed("target.unavailable") : null);
        await _world.RunAsync(flowId);
        _world.Target.Script = null;
        var before = await StateAsync(flowId);
        _world.Clock.Advance(TimeSpan.FromHours(2));
        Assert.IsType<AccessTokenResult.Issued>(await TokenAsync(sourceId));
        _tokens.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");
        await _world.RunAsync(flowId);
        var tokenRequests = _tokens.RequestCount;
        var reads = _world.Source.Reads.Count;
        var runs = (await _world.RunsAsync(flowId)).Count;

        // Act: an hour of the scheduler's checks.
        await _world.TicksAsync(720);
        await _world.RunsEndedAsync();
        var whilePaused = await _world.FlowAsync(flowId);
        var after = await StateAsync(flowId);
        var tokenRequestsAfterAnHour = _tokens.RequestCount;
        var readsAfterAnHour = _world.Source.Reads.Count;
        var runsAfterAnHour = (await _world.RunsAsync(flowId)).Count;
        await ReauthorizeAsync(targetId);
        await _world.TickAsync();
        await _world.RunsEndedAsync();
        var resumed = await _world.FlowAsync(flowId);

        // Assert
        Assert.Equal((FlowState.Paused, (PauseReason?)PauseReason.TargetReauthorization), (whilePaused.State, whilePaused.PauseReason));
        Assert.Equal((tokenRequests, reads, runs), (tokenRequestsAfterAnHour, readsAfterAnHour, runsAfterAnHour));
        Assert.Equal(before, after);
        Assert.Equal((FlowState.Active, (PauseReason?)null), (resumed.State, resumed.PauseReason));
        Assert.Equal(runs + 1, (await _world.RunsAsync(flowId)).Count);
        Assert.Equal(RunOutcome.Succeeded, (await _world.RunsAsync(flowId)).OrderBy(run => run.StartedAt).Last().Outcome);
        Assert.Equal(2, (await _world.LinksAsync(flowId)).Count);
    }

    // A flow paused for its connection is resumed only once every connection it names is connected; one paused for
    // another reason is never resumed by the scheduler.
    [Fact]
    public async Task ResumeFlowsForConnections_ResumesOnlyFlowsPausedForAConnectionThatIsConnected()
    {
        // Arrange
        var (connectedFlow, _, _) = await FlowAsync();
        var (otherReason, _, _) = await FlowAsync("Northwind mirror");
        var (stillRequired, _, _) = await FlowAsync("Robin mirror", targetId: await ConnectionSeed.ConnectedAsync(_world.Application, "Alex", "synthetic-refresh-token-alex", "synthetic-client-secret-alex", ReauthorizationReason.GrantRejected, ProviderKeys.Google));
        var now = _world.Clock.GetUtcNow().UtcDateTime;
        await _world.ChangeFlowAsync(connectedFlow, flow => flow.Pause(PauseReason.TargetReauthorization, now));
        await _world.ChangeFlowAsync(otherReason, flow => flow.Pause(PauseReason.GoogleQuota, now));
        await _world.ChangeFlowAsync(stillRequired, flow => flow.Pause(PauseReason.TargetReauthorization, now));

        // Act
        await using (var scope = _world.Application.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ResumeFlowsForConnections>().ExecuteAsync(TestContext.Current.CancellationToken);
        }

        // Assert
        var resumed = await _world.FlowAsync(connectedFlow);
        Assert.Equal((FlowState.Active, (DateTime?)_world.Clock.GetUtcNow().UtcDateTime), (resumed.State, resumed.NextDueAt));
        Assert.Equal(PauseReason.GoogleQuota, (await _world.FlowAsync(otherReason)).PauseReason);
        Assert.Equal(PauseReason.TargetReauthorization, (await _world.FlowAsync(stillRequired)).PauseReason);
    }

    // S-046's seventh criterion: a definition that cannot run pauses after its first failed run, with one item naming
    // the flow, and starts no run until it is resumed; a resume that fails again reopens that item.
    [Fact]
    public async Task Run_DefinitionNotRunnable_PausesWithOneItemAndRunsNoMoreUntilResumed()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var definition = RunWorld.Definition();
        definition["nodes"]![1]!["type"] = "synthetic.gone";
        var flowId = await FlowSeed.FlowAsync(_world.Application, definition);
        await _world.ChangeFlowAsync(flowId, flow => flow.Enable(_world.Clock.GetUtcNow().UtcDateTime));

        // Act
        await _world.TickAsync();
        await _world.RunsEndedAsync();
        var paused = await _world.FlowAsync(flowId);
        await _world.TicksAsync(120);
        await _world.RunsEndedAsync();
        var runsWhilePaused = (await _world.RunsAsync(flowId)).Count;
        var items = await ListAsync(browser);
        var resumedAgain = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/resume");
        await _world.TickAsync();
        await _world.RunsEndedAsync();
        var itemsAfterSecondPause = await OpenItemsAsync();
        await _world.ChangeFlowAsync(flowId, flow => flow.SaveDefinition(Api.Flows.FlowDefinition.FromJson(RunWorld.Definition().ToJsonString()), _world.Clock.GetUtcNow().UtcDateTime));
        var resumed = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/resume");
        var activeAfterResume = await _world.FlowAsync(flowId);
        await _world.TickAsync();
        await _world.RunsEndedAsync();

        // Assert
        Assert.Equal((FlowState.Paused, (PauseReason?)PauseReason.DefinitionNotRunnable), (paused.State, paused.PauseReason));
        Assert.Equal(1, runsWhilePaused);
        var item = Assert.Single(items);
        Assert.Equal((AttentionKinds.FlowDefinitionNotRunnable, flowId, "Contoso mirror"), (item.GetProperty("kind").GetString(), item.GetProperty("subject").GetProperty("id").GetGuid(), item.GetProperty("subject").GetProperty("label").GetString()));
        Assert.Equal(AttentionActions.ResumeFlow, item.GetProperty("action").GetProperty("kind").GetString());
        Assert.Equal(HttpStatusCode.NoContent, resumedAgain);
        var again = Assert.Single(itemsAfterSecondPause);
        Assert.Equal(item.GetProperty("id").GetGuid(), again.Id);
        Assert.True(again.LastSeenAt > again.FirstSeenAt);
        Assert.Equal(HttpStatusCode.NoContent, resumed);
        Assert.Equal(FlowState.Active, activeAfterResume.State);
        Assert.Equal(FlowState.Active, (await _world.FlowAsync(flowId)).State);
        Assert.Equal(RunOutcome.Succeeded, (await _world.RunsAsync(flowId)).OrderBy(run => run.StartedAt).Last().Outcome);
        Assert.Empty(await OpenItemsAsync());
    }

    // REQ-048, second scenario, and REQ-014, third scenario: a missing target calendar pauses with one item naming the
    // calendar and the Google connection; each resume resolves it, and the run that finds the calendar still missing
    // reopens it, so 100 resumes leave that one item, first seen at the first pause and last seen at the last.
    [Fact]
    public async Task Run_TargetCalendarMissingOverAHundredResumes_KeepsOneItemWithItsFirstAndLastSeenTimes()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var (flowId, _, targetId) = await FlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));
        _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Stop(StopReason.TargetCalendarMissing));
        await _world.RunAsync(flowId);
        var firstSeen = (await OpenItemsAsync()).Single().FirstSeenAt;

        // Act
        DateTime lastPause = default;
        var openAfterAResume = new List<int>();
        for (var resume = 0; resume < 100; resume++)
        {
            Assert.Equal(HttpStatusCode.NoContent, await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/resume"));
            openAfterAResume.Add((await OpenItemsAsync()).Count);
            await _world.RunAsync(flowId);
            lastPause = (await _world.FlowAsync(flowId)).PausedAt!.Value;
        }

        var items = await ListAsync(browser);
        var stored = await ReadItemsAsync();
        _world.Target.Script = null;
        await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/resume");
        await _world.RunAsync(flowId);

        // Assert
        var item = Assert.Single(items);
        Assert.Equal((AttentionKinds.FlowTargetCalendarMissing, flowId), (item.GetProperty("kind").GetString(), item.GetProperty("subject").GetProperty("id").GetGuid()));
        Assert.Equal(AttentionActions.ResumeFlow, item.GetProperty("action").GetProperty("kind").GetString());
        var calendar = item.GetProperty("targetCalendar");
        Assert.Equal(("Clients", targetId, "Fabrikam"), (calendar.GetProperty("name").GetString(), calendar.GetProperty("connectionId").GetGuid(), calendar.GetProperty("connectionLabel").GetString()));
        Assert.All(openAfterAResume, count => Assert.Equal(0, count));
        var single = Assert.Single(stored);
        Assert.Equal((firstSeen, lastPause), (single.FirstSeenAt, single.LastSeenAt));
        Assert.True(single.LastSeenAt > single.FirstSeenAt);
        Assert.Empty(await OpenItemsAsync());
        Assert.Equal(FlowState.Active, (await _world.FlowAsync(flowId)).State);
    }

    // Both connections need the owner: the run names the source, which it asks first. Once the source is connected again
    // the flow is no longer paused for it: the next check resumes it, and the run pauses it for the target without a
    // provider request, so the flow names the connection that still waits. Once that one is back, the flow continues.
    [Fact]
    public async Task Scheduler_BothConnectionsNeedReauthorization_NamesTheOneThatStillWaitsOnceTheOtherIsBack()
    {
        // Arrange
        var targetId = await ConnectionSeed.ConnectedAsync(_world.Application, "Fabrikam", TargetRefreshToken, TargetSecret, ReauthorizationReason.GrantRejected, ProviderKeys.Google);
        var (flowId, sourceId, _) = await FlowAsync(targetId: targetId);
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));
        await RequireReauthorizationAsync(sourceId);
        await _world.RunAsync(flowId);
        var first = await _world.FlowAsync(flowId);

        // Act
        await ReauthorizeAsync(sourceId, "contoso", SourceRefreshToken);
        await _world.TickAsync();
        await _world.RunsEndedAsync();
        var second = await _world.FlowAsync(flowId);
        var readsWhileTheTargetWaits = _world.Source.Reads.Count;
        var writesWhileTheTargetWaits = _world.Target.Requests.Count;
        await ReauthorizeAsync(targetId);
        await _world.TickAsync();
        await _world.RunsEndedAsync();

        // Assert
        Assert.Equal((FlowState.Paused, (PauseReason?)PauseReason.SourceReauthorization), (first.State, first.PauseReason));
        Assert.Equal((FlowState.Paused, (PauseReason?)PauseReason.TargetReauthorization), (second.State, second.PauseReason));
        Assert.Equal((0, 0), (readsWhileTheTargetWaits, writesWhileTheTargetWaits));
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Active, "cursor-1"), (flow.State, flow.CursorJson));
        Assert.Single(await _world.LinksAsync(flowId));
    }

    // The wave's rule for a flow's attention items (S-054): an open item can always be answered. A flow the owner
    // disabled while it was paused for a missing calendar or a definition that cannot run keeps its item; the resume
    // resolves it and leaves the flow disabled. Enabled again, a run that still meets the cause pauses the flow and
    // reopens that same item.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Resume_DisabledFlowWithItsPauseItemOpen_ResolvesItKeepsTheFlowDisabledAndTheNextRunReopensIt(bool calendarMissing)
    {
        // Arrange
        var reason = calendarMissing ? PauseReason.TargetCalendarMissing : PauseReason.DefinitionNotRunnable;
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await PausedForAsync(reason);
        var raised = Assert.Single(await OpenItemsAsync());
        await _world.ChangeFlowAsync(flowId, flow => flow.Disable());
        _world.Clock.Advance(TimeSpan.FromMinutes(5));

        // Act
        var status = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/resume");
        var disabled = await _world.FlowAsync(flowId);
        var openAfterTheResume = await OpenItemsAsync();
        await _world.ChangeFlowAsync(flowId, flow => flow.Enable(_world.Clock.GetUtcNow().UtcDateTime));
        await _world.RunAsync(flowId);

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Equal((FlowState.Disabled, (PauseReason?)null), (disabled.State, disabled.PauseReason));
        Assert.Empty(openAfterTheResume);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Paused, (PauseReason?)reason), (flow.State, flow.PauseReason));
        var reopened = Assert.Single(await OpenItemsAsync());
        Assert.Equal((raised.Id, raised.FirstSeenAt), (reopened.Id, reopened.FirstSeenAt));
        Assert.True(reopened.LastSeenAt > raised.LastSeenAt);
    }

    // An active flow that still has the item (disabled while paused, then enabled) is made due now by the resume; a
    // disabled flow without such an item, and one paused for a connection, still answer notPaused.
    [Fact]
    public async Task Resume_ActiveFlowWithItsPauseItemOpen_ResolvesItAndMakesTheFlowDue()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await PausedForAsync(PauseReason.TargetCalendarMissing);
        await _world.ChangeFlowAsync(flowId, flow => flow.Disable());
        await _world.ChangeFlowAsync(flowId, flow => flow.Enable(_world.Clock.GetUtcNow().UtcDateTime));
        var (withoutItem, _, _) = await FlowAsync("Northwind mirror");
        await _world.ChangeFlowAsync(withoutItem, flow => flow.Disable());
        _world.Clock.Advance(TimeSpan.FromMinutes(5));

        // Act
        var status = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/resume");
        using var refused = await browser.SendAsync(HttpMethod.Post, $"/api/flows/{withoutItem}/resume");

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Active, (DateTime?)_world.Clock.GetUtcNow().UtcDateTime), (flow.State, flow.NextDueAt));
        Assert.Empty(await OpenItemsAsync());
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var problem = await FlowManagementSeed.JsonAsync(refused);
        Assert.Equal(("notPaused", "disabled"), (problem.GetProperty("reason").GetString(), problem.GetProperty("state").GetString()));
    }

    // A calendar that is missing again after a run got past it is a new condition: a new item, first seen now, while the
    // earlier one stays resolved.
    [Fact]
    public async Task Run_TargetCalendarMissingAgainAfterASuccessfulRun_OpensANewItem()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await PausedForAsync(PauseReason.TargetCalendarMissing);
        var first = Assert.Single(await OpenItemsAsync());
        Assert.Equal(HttpStatusCode.NoContent, await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/resume"));
        _world.Target.Script = null;
        _world.Clock.Advance(TimeSpan.FromMinutes(5));
        await _world.RunAsync(flowId);
        Assert.Equal(FlowState.Active, (await _world.FlowAsync(flowId)).State);
        _world.Clock.Advance(TimeSpan.FromMinutes(5));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert("event-2", "Fabrikam review", RunWorld.At(15, 10)));
        _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Stop(StopReason.TargetCalendarMissing));

        // Act
        await _world.RunAsync(flowId);

        // Assert
        Assert.Equal(PauseReason.TargetCalendarMissing, (await _world.FlowAsync(flowId)).PauseReason);
        var open = Assert.Single(await OpenItemsAsync());
        Assert.NotEqual(first.Id, open.Id);
        Assert.True(open.FirstSeenAt > first.LastSeenAt.AddMinutes(9));
        Assert.Equal(2, (await ReadItemsAsync()).Count);
    }

    // A pause never keeps an item after its cause is gone: a flow disabled while paused keeps its item, and the first run
    // after the owner enables it with the cause gone (the definition corrected, the calendar back) resolves it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_EnabledAgainWithTheCauseGone_ResolvesTheItemThatWasLeftOpen(bool calendarMissing)
    {
        // Arrange
        var flowId = await PausedForAsync(calendarMissing ? PauseReason.TargetCalendarMissing : PauseReason.DefinitionNotRunnable);
        await _world.ChangeFlowAsync(flowId, flow => flow.Disable());
        Assert.Single(await OpenItemsAsync());
        _world.Target.Script = null;
        if (!calendarMissing)
        {
            await _world.ChangeFlowAsync(flowId, flow => flow.SaveDefinition(Api.Flows.FlowDefinition.FromJson(RunWorld.Definition().ToJsonString()), _world.Clock.GetUtcNow().UtcDateTime));
        }

        await _world.ChangeFlowAsync(flowId, flow => flow.Enable(_world.Clock.GetUtcNow().UtcDateTime));

        // Act
        await _world.RunAsync(flowId);

        // Assert
        Assert.Equal(FlowState.Active, (await _world.FlowAsync(flowId)).State);
        Assert.Empty(await OpenItemsAsync());
    }

    // A flow being deleted has nothing to resume, even with a pause item still open.
    [Fact]
    public async Task Resume_FlowBeingDeletedWithItsPauseItemOpen_AnswersNotPaused()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await PausedForAsync(PauseReason.TargetCalendarMissing);
        await _world.ChangeFlowAsync(flowId, flow => flow.StartDeleting(DeletionChoice.Remove));

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/flows/{flowId}/resume");

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(FlowState.Deleting, (await _world.FlowAsync(flowId)).State);
        Assert.Single(await OpenItemsAsync());
    }

    // A flow the owner disabled while it waited for its connection stays disabled when the connection is back.
    [Fact]
    public async Task Scheduler_FlowDisabledWhilePausedForItsConnection_StaysDisabledWhenTheConnectionIsBack()
    {
        // Arrange
        var (flowId, sourceId, _) = await FlowAsync();
        await RequireReauthorizationAsync(sourceId);
        await _world.RunAsync(flowId);
        Assert.Equal(PauseReason.SourceReauthorization, (await _world.FlowAsync(flowId)).PauseReason);
        await _world.ChangeFlowAsync(flowId, flow => flow.Disable());
        var runs = (await _world.RunsAsync(flowId)).Count;

        // Act
        await ReauthorizeAsync(sourceId, "contoso", SourceRefreshToken);
        await _world.TicksAsync(3);
        await _world.RunsEndedAsync();

        // Assert
        Assert.Equal(FlowState.Disabled, (await _world.FlowAsync(flowId)).State);
        Assert.Equal(runs, (await _world.RunsAsync(flowId)).Count);
    }

    private async Task<Guid> PausedForAsync(PauseReason reason)
    {
        Guid flowId;
        if (reason is PauseReason.DefinitionNotRunnable)
        {
            var definition = RunWorld.Definition();
            definition["nodes"]![1]!["type"] = "synthetic.gone";
            flowId = await FlowSeed.FlowAsync(_world.Application, definition);
            await _world.ChangeFlowAsync(flowId, flow => flow.Enable(_world.Clock.GetUtcNow().UtcDateTime));
        }
        else
        {
            (flowId, _, _) = await FlowAsync();
            _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));
            _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Stop(StopReason.TargetCalendarMissing));
        }

        await _world.RunAsync(flowId);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Paused, (PauseReason?)reason), (flow.State, flow.PauseReason));
        return flowId;
    }

    private async Task RequireReauthorizationAsync(Guid connectionId)
    {
        await using var scope = _world.Application.Services.CreateAsyncScope();
        var connection = (await scope.ServiceProvider.GetRequiredService<IConnectionRepository>().FindAsync(connectionId, TestContext.Current.CancellationToken))!;
        Assert.IsType<ConnectionChange.Applied>(connection.RequireReauthorization(ReauthorizationReason.GrantRejected, "synthetic-provider-code"));
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<(Guid FlowId, Guid SourceId, Guid TargetId)> FlowAsync(string name = "Contoso mirror", Guid? targetId = null)
    {
        var label = name.Split(' ')[0];
        var sourceId = await ConnectionSeed.ConnectedAsync(_world.Application, label, label == "Contoso" ? SourceRefreshToken : $"synthetic-refresh-token-{label.ToLowerInvariant()}", label == "Contoso" ? SourceSecret : null);
        var target = targetId ?? await TargetAsync();
        var definition = RunWorld.Definition();
        definition["nodes"]![0]!["connectionId"] = sourceId;
        definition["nodes"]![2]!["connectionId"] = target;
        definition["nodes"]![2]!["settings"] = new System.Text.Json.Nodes.JsonObject { ["calendarId"] = "synthetic-calendar-clients", ["calendarName"] = "Clients" };
        var flowId = await FlowSeed.FlowAsync(_world.Application, definition, name);
        await _world.ChangeFlowAsync(flowId, flow => flow.Enable(_world.Clock.GetUtcNow().UtcDateTime));
        return (flowId, sourceId, target);
    }

    private async Task<Guid> TargetAsync() =>
        _targetId ??= await ConnectionSeed.ConnectedAsync(_world.Application, "Fabrikam", TargetRefreshToken, TargetSecret, provider: ProviderKeys.Google);

    private async Task<AccessTokenResult> TokenAsync(Guid connectionId) =>
        await _world.Application.Services.GetRequiredService<IAccessTokenSource>().GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken);

    private Task<Connection> ConnectionAsync(Guid connectionId) =>
        _world.ReadAsync(database => database.Connections.AsNoTracking().SingleAsync(connection => connection.Id == connectionId));

    private Task<List<AttentionItem>> OpenItemsAsync() =>
        _world.ReadAsync(database => database.AttentionItems.AsNoTracking().Where(item => item.ResolvedAt == null).ToListAsync());

    private Task<List<AttentionItem>> ReadItemsAsync() =>
        _world.ReadAsync(database => database.AttentionItems.AsNoTracking().ToListAsync());

    private static async Task<List<System.Text.Json.JsonElement>> ListAsync(Browser browser) =>
        [.. (await FlowManagementSeed.GetAsync(browser, "/api/attention")).GetProperty("items").EnumerateArray()];

    // The flow's cursor, links and retry items as stored, every column.
    private async Task<string> StateAsync(Guid flowId)
    {
        var flow = await _world.FlowAsync(flowId);
        var links = (await _world.LinksAsync(flowId)).OrderBy(link => link.SourceKey, StringComparer.Ordinal)
            .Select(link => System.Text.Json.JsonSerializer.Serialize(link));
        var retries = (await _world.RetryItemsAsync(flowId)).OrderBy(item => item.SourceKey, StringComparer.Ordinal)
            .Select(item => System.Text.Json.JsonSerializer.Serialize(item));
        return string.Join('\n', [flow.CursorJson ?? "", flow.NextRebaselineAt?.ToString("O") ?? "", .. links, .. retries]);
    }

    // The owner signs in again with the same account: the connection is connected and its item resolved in one save, as
    // the completion of an authorization stores them.
    private async Task ReauthorizeAsync(Guid connectionId, string label = "fabrikam", string refreshToken = TargetRefreshToken)
    {
        await using var scope = _world.Application.Services.CreateAsyncScope();
        var protector = scope.ServiceProvider.GetRequiredService<ICredentialProtector>();
        var connection = (await scope.ServiceProvider.GetRequiredService<IConnectionRepository>().FindAsync(connectionId, TestContext.Current.CancellationToken))!;
        Assert.IsType<AuthorizationCompletion.Completed>(connection.CompleteAuthorization(
            new AuthorizationGrant
            {
                Account = new AuthorizedAccount($"synthetic-account-of-{label}", ConnectionSeed.AccountName),
                RefreshToken = protector.Protect(CredentialKind.RefreshToken, refreshToken),
                GrantedScopes = new HashSet<string> { SyntheticAuthorizationProfile.RequiredScope },
            },
            _world.Clock.GetUtcNow().UtcDateTime));
        await scope.ServiceProvider.GetRequiredService<ConnectionAttention>().ConnectedAsync(connection, _world.Clock.GetUtcNow().UtcDateTime, TestContext.Current.CancellationToken);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}

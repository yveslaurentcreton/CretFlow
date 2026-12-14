using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Tests.Runs;

// What a run records (REQ-049, REQ-016) and what the link store keeps of each applied item.
public sealed class RunRecordTests : IDisposable
{
    private readonly RunWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task Execute_RunThatCreatedTwoUpdatedOneAndFailedOne_IsStoredWithThoseCountsInTotalAndOnTheActionAndFourItems()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-c", "Northwind Traders call", RunWorld.At(15, 9)));
        await _world.RunAsync(flowId);
        _world.Source.Batch(
            "cursor-1",
            "cursor-2",
            SyntheticSource.Upsert("event-a", "Contoso planning", RunWorld.At(14, 10)),
            SyntheticSource.Upsert("event-b", "Fabrikam review", RunWorld.At(14, 12)),
            SyntheticSource.Upsert("event-c", "Northwind Traders call", RunWorld.At(15, 10)),
            SyntheticSource.Upsert("event-d", "Contoso retrospective", RunWorld.At(16, 14)));
        _world.Target.Script = (request, _) => Task.FromResult<ApplyOutcome?>(request.SourceKey == "event-d" ? new ApplyOutcome.Failed("badRequest") : null);

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        var run = Assert.Single(await _world.RunsAsync(flowId), run => run.Id == result.RunId);
        Assert.Equal((4, 2, 1, 1, 0, 0, 0, 0), Counts(run.Counts));
        var nodes = await _world.NodesAsync(run.Id);
        Assert.Equal(["source", "shape", "target"], nodes.Select(node => node.NodeId));
        var action = nodes[2];
        Assert.Equal((4, 2, 1, 1, 0, 0, 0, 0), Counts(action.Counts));
        Assert.Equal(RunOutcome.FailedItems, action.Outcome);
        Assert.Equal(4, nodes[0].Counts.Read);
        Assert.Equal(RunOutcome.Succeeded, nodes[0].Outcome);
        var items = await _world.ItemsAsync(run.Id);
        Assert.Equal([RunItemAction.Created, RunItemAction.Created, RunItemAction.Updated, RunItemAction.Failed], items.Select(item => item.Action));
        Assert.Equal(["Contoso planning", "Fabrikam review", "Northwind Traders call", "Contoso retrospective"], items.Select(item => item.Title));
        Assert.Equal((RunOutcome.FailedItems, RunReason.Schedule, 1L, "Contoso mirror"), (run.Outcome, run.Reason, run.FlowVersion, run.FlowName));
        Assert.NotNull(run.Duration);
    }

    [Fact]
    public async Task Execute_ItemMovedFromTenToElevenWithANewTitle_RecordsItsLinkAndTheChangedTimeAndTitleWithBeforeAndAfter()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Weekly sync", RunWorld.At(14, 10)));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert("event-1", "Weekly sync with Contoso", RunWorld.At(14, 11)));
        await _world.RunAsync(flowId);

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        var link = Assert.Single(await _world.LinksAsync(flowId));
        var item = Assert.Single(await _world.ItemsAsync(result.RunId));
        Assert.Equal((RunItemAction.Updated, (Guid?)link.Id, "target"), (item.Action, item.LinkId, item.NodeId));
        Assert.Equal(
            [
                (RunItemFieldName.Time, "2026-12-14T10:00:00Z/2026-12-14T10:30:00Z", "2026-12-14T11:00:00Z/2026-12-14T11:30:00Z"),
                (RunItemFieldName.Title, "Weekly sync", "Weekly sync with Contoso"),
            ],
            item.Fields.OrderBy(field => field.Field).Select(field => (field.Field, field.Before, field.After)));
    }

    [Fact]
    public async Task Execute_ThirdVersionOfAnItem_ComparesWithTheValuesTheLatestItemRecorded()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Weekly sync", RunWorld.At(14, 10)));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert("event-1", "Weekly sync", RunWorld.At(14, 11)));
        _world.Source.Batch("cursor-2", "cursor-3", SyntheticSource.Upsert("event-1", "Weekly sync with Contoso", RunWorld.At(14, 11)));
        await _world.RunAsync(flowId);
        await _world.RunAsync(flowId);

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        var item = Assert.Single(await _world.ItemsAsync(result.RunId));
        var field = Assert.Single(item.Fields);
        Assert.Equal((RunItemFieldName.Title, "Weekly sync", "Weekly sync with Contoso"), (field.Field, field.Before, field.After));
    }

    [Fact]
    public async Task Execute_DefinitionWithANodeTypeThatIsGone_RecordsAFailedRunReadsNothingAndPausesTheFlow()
    {
        // Arrange
        var definition = RunWorld.Definition();
        definition["nodes"]![1]!["type"] = "synthetic.gone";
        var flowId = await FlowSeed.FlowAsync(_world.Application, definition);
        await _world.ChangeFlowAsync(flowId, flow => flow.Enable(_world.Clock.GetUtcNow().UtcDateTime));

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.Failed, result.Outcome);
        Assert.Equal(RunNotes.DefinitionNotRunnable, Assert.Single(await _world.RunsAsync(flowId)).Note);
        Assert.Empty(_world.Source.Reads);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Paused, (PauseReason?)PauseReason.DefinitionNotRunnable), (flow.State, flow.PauseReason));
    }

    [Fact]
    public async Task Execute_NewItem_RecordsEveryFieldWithAnEmptyBefore()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        var source = SyntheticSource.Event("event-1", "Contoso planning", RunWorld.At(14, 10)) with { LocationDisplayName = "Contoso office" };
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(source));

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        var item = Assert.Single(await _world.ItemsAsync(result.RunId));
        Assert.Equal(
            [
                (RunItemFieldName.Time, null, "2026-12-14T10:00:00Z/2026-12-14T10:30:00Z"),
                (RunItemFieldName.Title, null, "Contoso planning"),
                (RunItemFieldName.Location, null, "Contoso office"),
                (RunItemFieldName.ResponseState, null, "organizer"),
            ],
            item.Fields.OrderBy(field => field.Field).Select(field => (field.Field, (string?)field.Before, field.After)));
        Assert.Equal(RunWorld.At(14, 10), item.EventStartUtc);
    }

    [Fact]
    public async Task Execute_TitleRetentionOfZero_RecordsNoTitleAndNoTitleOrLocationField()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        SqliteFile.Execute(_world.Directory.DatabasePath, "UPDATE FlowDefaults SET TitleRetentionDays = 0");
        var source = SyntheticSource.Event("event-1", "Contoso planning", RunWorld.At(14, 10)) with { LocationDisplayName = "Contoso office" };
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(source));

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        var item = Assert.Single(await _world.ItemsAsync(result.RunId));
        Assert.Null(item.Title);
        Assert.Equal([RunItemFieldName.Time, RunItemFieldName.ResponseState], item.Fields.Select(field => field.Field).Order());
    }

    [Fact]
    public async Task Execute_AfterANewVersionOfTheDefinitionWasSaved_RecordsTheVersionEachRunExecuted()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        var first = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));
        await _world.ChangeFlowAsync(
            flowId,
            _ => { },
            (flows, flow) => flows.AddVersion(flow.SaveDefinition(FlowDefinition.FromJson(RunWorld.Definition(new() { ["intervalMinutes"] = 5 }).ToJsonString()), RunWorld.Start.UtcDateTime)!));

        // Act
        var second = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        var runs = await _world.RunsAsync(flowId);
        Assert.Equal(1L, runs.Single(run => run.Id == first.RunId).FlowVersion);
        Assert.Equal(2L, runs.Single(run => run.Id == second.RunId).FlowVersion);
    }

    [Fact]
    public async Task Execute_ItemsWithEachMark_StoreTheMarkOnTheirLinks()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        var invitation = SyntheticSource.Event("event-unanswered", "Contoso invitation", RunWorld.At(14, 10)) with { IsOrganizer = false, ResponseRequested = true, ResponseStatus = ResponseStatus.NotResponded };
        _world.Source.Batch(
            null,
            "cursor-1",
            SyntheticSource.Upsert(invitation),
            SyntheticSource.Upsert(invitation with { SourceKey = "event-tentative", ResponseStatus = ResponseStatus.TentativelyAccepted }),
            SyntheticSource.Upsert(invitation with { SourceKey = "event-declined", ResponseStatus = ResponseStatus.Declined }),
            SyntheticSource.Upsert(invitation with { SourceKey = "event-accepted", ResponseStatus = ResponseStatus.Accepted }));

        // Act
        await _world.RunAsync(flowId);

        // Assert
        var marks = (await _world.LinksAsync(flowId)).ToDictionary(link => link.SourceKey, link => link.Mark);
        Assert.Equal(MirrorMark.Unanswered, marks["event-unanswered"]);
        Assert.Equal(MirrorMark.Tentative, marks["event-tentative"]);
        Assert.Equal(MirrorMark.Declined, marks["event-declined"]);
        Assert.Equal(MirrorMark.None, marks["event-accepted"]);
        Assert.Equal(4, _world.Target.Requests.Count(request => request.Event!.Mark == marks[request.SourceKey]));
    }

    [Fact]
    public async Task Execute_RemovalOfALinkedEvent_PassesTheLinkToTheActionAndDeletesIt()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)), SyntheticSource.Upsert("event-2", "Fabrikam review", RunWorld.At(14, 12)));
        _world.Source.Batch("cursor-1", "cursor-2", new SourceRemoval("event-1"));
        await _world.RunAsync(flowId);
        var link = (await _world.LinksAsync(flowId)).Single(link => link.SourceKey == "event-1");

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        var removal = _world.Target.Requests[^1];
        Assert.Null(removal.Event);
        Assert.Equal(link.ToEntry(), removal.Link);
        Assert.Equal(["event-2"], (await _world.LinksAsync(flowId)).Select(remaining => remaining.SourceKey));
        var item = Assert.Single(await _world.ItemsAsync(result.RunId));
        Assert.Equal((RunItemAction.Removed, (Guid?)link.Id, RunWorld.At(14, 10)), (item.Action, item.LinkId, item.EventStartUtc));
        Assert.Equal(1, (await _world.RunsAsync(flowId)).Single(run => run.Id == result.RunId).Counts.Removed);
    }

    // A processor that filters out an item with an active link (a meeting declined or cancelled since): the mirror goes.
    [Fact]
    public async Task Execute_ItemFilteredOutWithAnActiveLink_PassesARemovalWithTheLinkToTheActionAndDeletesIt()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        var meeting = SyntheticSource.Event("event-1", "Contoso planning", RunWorld.At(14, 10));
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(meeting));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert(meeting with { IsCancelled = true }));
        await _world.RunAsync(flowId);
        var link = Assert.Single(await _world.LinksAsync(flowId));

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        var removal = _world.Target.Requests[^1];
        Assert.Equal(("event-1", (MirrorEvent?)null, link.ToEntry()), (removal.SourceKey, removal.Event, removal.Link));
        Assert.Empty(await _world.LinksAsync(flowId));
        var item = Assert.Single(await _world.ItemsAsync(result.RunId));
        Assert.Equal((RunItemAction.Removed, (Guid?)link.Id, "target"), (item.Action, item.LinkId, item.NodeId));
        Assert.Equal("cursor-2", (await _world.FlowAsync(flowId)).CursorJson);
    }

    [Fact]
    public async Task Execute_TriggerAnswersFailed_RecordsAFailedRunWithTheCodeAndLeavesTheCursor()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));
        _world.Source.Answer("cursor-1", new TriggerResult.Failed("unavailable"));
        await _world.RunAsync(flowId);

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.Failed, result.Outcome);
        var run = (await _world.RunsAsync(flowId)).Single(run => run.Id == result.RunId);
        Assert.Equal((RunOutcome.Failed, "unavailable"), (run.Outcome, run.Note));
        Assert.Equal(RunOutcome.Failed, (await _world.NodesAsync(run.Id))[0].Outcome);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal(("cursor-1", FlowState.Active), (flow.CursorJson, flow.State));
    }

    [Fact]
    public async Task Execute_SnapshotBatchAfterARejectedDelta_IsRecordedAsARebaselineNotingDeltaRejected()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Snapshot(null, "cursor-1", SnapshotReason.DeltaRejected, SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        var run = Assert.Single(await _world.RunsAsync(flowId));
        Assert.Equal((RunReason.Rebaseline, RunNotes.DeltaRejected, RunOutcome.Succeeded), (run.Reason, run.Note, result.Outcome));
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal(RunWorld.Start.UtcDateTime, flow.LastRebaselineAt);
        Assert.NotNull(flow.NextRebaselineAt);
    }

    private static (int Read, int Created, int Updated, int Failed, int Removed, int Retired, int Recreated, int Skipped) Counts(RunCounts counts) =>
        (counts.Read, counts.Created, counts.Updated, counts.Failed, counts.Removed, counts.Retired, counts.Recreated, counts.Skipped);
}

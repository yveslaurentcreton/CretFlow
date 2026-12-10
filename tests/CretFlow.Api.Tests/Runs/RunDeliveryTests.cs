using CretFlow.Api.Runs;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Tests.Runs;

// The delivery semantics against the synthetic nodes: the cursor follows the batch (REQ-038), an unchanged item makes
// no action call (REQ-039), and a failed item goes to the retry set without holding the cursor (REQ-042).
public sealed class RunDeliveryTests : IDisposable
{
    private readonly RunWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task Execute_ProcessKilledAfterFourOfTenItemsWereApplied_RestartAppliesTheOtherSixWithoutRewritingTheFourAndStoresTheCursor()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        var items = Enumerable.Range(1, 10).Select(number => SyntheticSource.Upsert($"event-{number:00}", $"Contoso sync {number}", RunWorld.At(14, 8 + number))).ToArray();
        _world.Source.Batch(null, "cursor-1", items);
        var kill = ProcessKill.At(_world, RunHook.AfterLinkSaved, occurrence: 4);
        await Assert.ThrowsAsync<ProcessKilledException>(() => _world.RunAsync(flowId));
        _world.AtHook = null;
        _world.RestartOn(kill.Copy!);

        // Act
        var result = await _world.RunAsync(flowId);

        // Assert
        var finished = Assert.IsType<RunExecution.Finished>(result);
        Assert.Equal(RunOutcome.Succeeded, finished.Outcome);
        Assert.Equal([null, null], _world.Source.Reads.Select(read => read.CursorJson));
        var afterRestart = _world.Target.Requests.Skip(4).Select(request => request.SourceKey).ToList();
        Assert.Equal(items.Skip(4).Select(item => item.SourceKey), afterRestart);
        Assert.Equal(10, (await _world.LinksAsync(flowId)).Count);
        Assert.Equal("cursor-1", (await _world.FlowAsync(flowId)).CursorJson);
    }

    // The crash points before a link is saved: after the read (nothing written), and after the target accepted an update or
    // a removal whose link was not saved yet. The restart reads the same batch and sends each write whose link was not
    // saved again, with the link as it was stored, so nothing is lost and the link store ends as the source says.
    [Theory]
    [InlineData(nameof(RunHook.AfterBatchRead), 1, 0, "event-1 event-2")]
    [InlineData(nameof(RunHook.AfterTargetWrite), 1, 1, "event-1 event-2")]
    [InlineData(nameof(RunHook.AfterTargetWrite), 2, 2, "event-2")]
    public async Task Execute_ProcessKilledBeforeALinkWasSaved_RestartSendsTheUnsavedWritesAgainAndEndsAsTheSourceSays(string hook, int occurrence, int requestsBeforeTheKill, string sentAgain)
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)), SyntheticSource.Upsert("event-2", "Fabrikam review", RunWorld.At(14, 12)));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 11)), new SourceRemoval("event-2"));
        await _world.RunAsync(flowId);
        var stored = (await _world.LinksAsync(flowId)).ToDictionary(link => link.SourceKey, link => link.ToEntry());
        var requestsBefore = _world.Target.Requests.Count;
        var kill = ProcessKill.At(_world, Enum.Parse<RunHook>(hook), occurrence);
        await Assert.ThrowsAsync<ProcessKilledException>(() => _world.RunAsync(flowId));
        _world.AtHook = null;
        _world.RestartOn(kill.Copy!);

        // Act
        var result = await _world.RunAsync(flowId);

        // Assert
        Assert.Equal(RunOutcome.Succeeded, Assert.IsType<RunExecution.Finished>(result).Outcome);
        Assert.Equal(["cursor-1", "cursor-1"], _world.Source.Reads.Skip(1).Select(read => read.CursorJson));
        Assert.Equal(requestsBefore + requestsBeforeTheKill, _world.Target.Requests.Count - sentAgain.Split(' ').Length);
        var afterRestart = _world.Target.Requests.Skip(requestsBefore + requestsBeforeTheKill).ToList();
        Assert.Equal(sentAgain.Split(' ').Select(key => (key, stored[key])), afterRestart.Select(request => (request.SourceKey, request.Link!)));
        if (requestsBeforeTheKill > 0)
        {
            var lost = _world.Target.Requests[requestsBefore + requestsBeforeTheKill - 1];
            Assert.Equal((lost.SourceKey, lost.Event?.ContentHash), (afterRestart[0].SourceKey, afterRestart[0].Event?.ContentHash));
        }

        var link = Assert.Single(await _world.LinksAsync(flowId));
        Assert.Equal(("event-1", RunWorld.At(14, 11)), (link.SourceKey, link.StartUtc));
        Assert.Equal("cursor-2", (await _world.FlowAsync(flowId)).CursorJson);
    }

    [Fact]
    public async Task Execute_BatchListingOneSourceKeyTwice_CallsTheActionOnceWithTheLaterData()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(
            null,
            "cursor-1",
            SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)),
            SyntheticSource.Upsert("event-2", "Fabrikam review", RunWorld.At(14, 12)),
            SyntheticSource.Upsert("event-1", "Contoso planning, moved", RunWorld.At(14, 11)));

        // Act
        await _world.RunAsync(flowId);

        // Assert
        var calls = _world.Target.Requests.Where(request => request.SourceKey == "event-1").ToList();
        var call = Assert.Single(calls);
        Assert.Equal("Contoso planning, moved", call.Event!.Title);
        Assert.Equal(RunWorld.At(14, 11), call.Event.Start.Utc);
        Assert.Equal(2, _world.Target.Requests.Count);
    }

    [Fact]
    public async Task Execute_ReplayedBatchWhoseItemsAreUnchanged_MakesNoActionCallAndRecordsNoItem()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        var items = new SourceItem[]
        {
            SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)),
            SyntheticSource.Upsert("event-2", "Fabrikam review", RunWorld.At(14, 12)),
            SyntheticSource.Upsert("event-3", "Northwind Traders call", RunWorld.At(15, 9)),
        };
        _world.Source.Batch(null, "cursor-1", items);
        _world.Source.Batch("cursor-1", "cursor-2", items);
        await _world.RunAsync(flowId);

        // Act
        var replay = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(3, _world.Target.Requests.Count);
        Assert.Equal(RunOutcome.Succeeded, replay.Outcome);
        Assert.Empty(await _world.ItemsAsync(replay.RunId));
        Assert.Equal("cursor-2", (await _world.FlowAsync(flowId)).CursorJson);
    }

    [Fact]
    public async Task Execute_OneItemFailsWhileTwentySucceed_AppliesTheTwentyMovesTheCursorAndKeepsTheOneInTheRetrySetWithItsRunItem()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        var items = Enumerable.Range(1, 21).Select(number => (SourceItem)SyntheticSource.Upsert($"event-{number:00}", $"Contoso sync {number}", RunWorld.At(14, 0).AddMinutes(30 * number))).ToArray();
        _world.Source.Batch(null, "cursor-1", items);
        _world.Target.Script = (request, _) => Task.FromResult<ApplyOutcome?>(request.SourceKey == "event-11" ? new ApplyOutcome.Failed("badRequest") : null);

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.FailedItems, result.Outcome);
        var links = await _world.LinksAsync(flowId);
        Assert.Equal(20, links.Count);
        Assert.DoesNotContain(links, link => link.SourceKey == "event-11");
        Assert.Equal("cursor-1", (await _world.FlowAsync(flowId)).CursorJson);
        var retry = Assert.Single(await _world.RetryItemsAsync(flowId));
        Assert.Equal(("event-11", RetryOperation.Upsert, 1, "badRequest", false), (retry.SourceKey, retry.Operation, retry.Attempts, retry.LastErrorCode, retry.Abandoned));
        Assert.Equal(RunWorld.Start.UtcDateTime + RetryItem.FirstBackoff, retry.NextAttemptAt);
        Assert.Equal(RunWorld.At(14, 0).AddMinutes(330), retry.EventStartUtc);
        var failed = Assert.Single(await _world.ItemsAsync(result.RunId), item => item.Action == RunItemAction.Failed);
        Assert.Equal(("target", "badRequest", SyntheticHash.Of("event-11"), (Guid?)null), (failed.NodeId, failed.ErrorCode, failed.SourceKeyHash, failed.LinkId));
        Assert.Equal(RunWorld.At(14, 0).AddMinutes(330), failed.EventStartUtc);
    }

    [Fact]
    public async Task Execute_ItemThatFailedBeforeAndNowSucceeds_LeavesTheRetrySetWithItsLinkSaved()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        var item = SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10));
        _world.Source.Batch(null, "cursor-1", item);
        _world.Source.Batch("cursor-1", "cursor-2", item);
        _world.Target.Script = (_, number) => Task.FromResult<ApplyOutcome?>(number == 1 ? new ApplyOutcome.Failed("unavailable") : null);
        await _world.RunAsync(flowId);

        // Act
        await _world.RunAsync(flowId);

        // Assert
        Assert.Empty(await _world.RetryItemsAsync(flowId));
        Assert.Single(await _world.LinksAsync(flowId));
    }

    // An item whose write failed, and whose next version needs no write: the mirror already is what the source says (the
    // change was undone), the event is gone and had no mirror, or it is filtered out and had none. Its retry item would
    // otherwise be read again at every run (S-026) and never leave the retry set.
    [Theory]
    [InlineData("changeUndone")]
    [InlineData("removedWithoutMirror")]
    [InlineData("filteredOutWithoutMirror")]
    public async Task Execute_ItemThatFailedBeforeAndNowNeedsNoWrite_LeavesTheRetrySet(string nextVersion)
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        var original = SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10));
        var hasMirror = nextVersion == "changeUndone";
        if (hasMirror)
        {
            _world.Source.Batch(null, "cursor-0", original);
            await _world.RunAsync(flowId);
        }

        var failing = hasMirror ? SyntheticSource.Upsert("event-1", "Contoso planning, moved", RunWorld.At(14, 11)) : original;
        _world.Source.Batch(hasMirror ? "cursor-0" : null, "cursor-1", failing);
        _world.Target.Script = (request, _) => Task.FromResult<ApplyOutcome?>(request.Event?.Title == failing.Event.Subject ? new ApplyOutcome.Failed("unavailable") : null);
        await _world.RunAsync(flowId);
        Assert.Single(await _world.RetryItemsAsync(flowId));
        SourceItem next = nextVersion switch
        {
            "changeUndone" => original,
            "removedWithoutMirror" => new SourceRemoval("event-1"),
            _ => SyntheticSource.Upsert(SyntheticSource.Event("event-1", "Contoso planning", RunWorld.At(14, 10)) with { IsCancelled = true }),
        };
        _world.Source.Batch("cursor-1", "cursor-2", next);
        var requestsBefore = _world.Target.Requests.Count;

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.Succeeded, result.Outcome);
        Assert.Equal(requestsBefore, _world.Target.Requests.Count);
        Assert.Empty(await _world.RetryItemsAsync(flowId));
        Assert.Equal(hasMirror ? 1 : 0, (await _world.LinksAsync(flowId)).Count);
        Assert.Equal("cursor-2", (await _world.FlowAsync(flowId)).CursorJson);
    }
}

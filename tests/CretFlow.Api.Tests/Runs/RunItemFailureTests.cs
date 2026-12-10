using CretFlow.Api.Runs;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Tests.Runs;

// An exception a processor or the action throws for one item is that item's failure, not the run's: the item is recorded
// as failed with a code naming the step and the exception's type, goes to the retry set, and the run goes on. The
// exception's message, which may hold content, is stored and logged nowhere. The run's own cancellation is no failure.
public sealed class RunItemFailureTests : IDisposable
{
    private const string ActionMessageTitle = "Fabrikam review the target refused";

    private readonly RunWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task Execute_ProcessorThrowsForOneItemOfThree_AppliesTheOtherTwoAndKeepsTheOneInTheRetrySetWithItsRunItem()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(
            null,
            "cursor-1",
            SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)),
            SyntheticSource.Upsert("event-2", PassThroughProcessor.ThrowingSubject, RunWorld.At(14, 12)),
            SyntheticSource.Upsert("event-3", "Northwind Traders call", RunWorld.At(15, 9)));

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.FailedItems, result.Outcome);
        Assert.Equal(["event-1", "event-3"], _world.Target.Requests.Select(request => request.SourceKey));
        Assert.Equal("cursor-1", (await _world.FlowAsync(flowId)).CursorJson);
        var retry = Assert.Single(await _world.RetryItemsAsync(flowId));
        Assert.Equal(("event-2", RetryOperation.Upsert, "shape.ArgumentOutOfRangeException", RunWorld.At(14, 12)), (retry.SourceKey, retry.Operation, retry.LastErrorCode, retry.EventStartUtc));
        var failed = Assert.Single(await _world.ItemsAsync(result.RunId), item => item.Action == RunItemAction.Failed);
        Assert.Equal(("shape", "shape.ArgumentOutOfRangeException", (string?)null), (failed.NodeId, failed.ErrorCode, failed.Title));
        var shape = (await _world.NodesAsync(result.RunId)).Single(node => node.NodeId == "shape");
        Assert.Equal((1, RunOutcome.FailedItems), (shape.Counts.Failed, shape.Outcome));
        AssertNowhere(PassThroughProcessor.ThrowingSubject);
    }

    [Fact]
    public async Task Execute_ActionThrowsForOneItemOfThree_AppliesTheOtherTwoAndKeepsTheOneInTheRetrySetWithItsRunItem()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(
            null,
            "cursor-1",
            SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)),
            SyntheticSource.Upsert("event-2", ActionMessageTitle, RunWorld.At(14, 12)),
            SyntheticSource.Upsert("event-3", "Northwind Traders call", RunWorld.At(15, 9)));
        _world.Target.Script = (request, _) => request.SourceKey == "event-2"
            ? throw new HttpRequestException($"The target refused {request.Event!.Title}.")
            : Task.FromResult<ApplyOutcome?>(null);

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.FailedItems, result.Outcome);
        Assert.Equal(["event-1", "event-3"], (await _world.LinksAsync(flowId)).Select(link => link.SourceKey));
        Assert.Equal("cursor-1", (await _world.FlowAsync(flowId)).CursorJson);
        var retry = Assert.Single(await _world.RetryItemsAsync(flowId));
        Assert.Equal(("event-2", RetryOperation.Upsert, "apply.HttpRequestException"), (retry.SourceKey, retry.Operation, retry.LastErrorCode));
        var failed = Assert.Single(await _world.ItemsAsync(result.RunId), item => item.Action == RunItemAction.Failed);
        Assert.Equal(("target", "apply.HttpRequestException"), (failed.NodeId, failed.ErrorCode));
        AssertNowhere("The target refused");
    }

    [Fact]
    public async Task Execute_ActionThrowsBecauseTheRunIsCancelled_EndsInterruptedWithoutAFailedItem()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(
            null,
            "cursor-1",
            SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)),
            SyntheticSource.Upsert("event-2", "Fabrikam review", RunWorld.At(14, 12)));
        using var stopping = new CancellationTokenSource();
        _world.Target.Script = async (_, number) =>
        {
            if (number == 2)
            {
                await stopping.CancelAsync();
                stopping.Token.ThrowIfCancellationRequested();
            }

            return null;
        };

        // Act
        var result = await _world.RunUntilStoppedAsync(flowId, RunReason.Schedule, stopping.Token);

        // Assert
        Assert.IsType<RunExecution.Interrupted>(result);
        Assert.Empty(await _world.RetryItemsAsync(flowId));
        Assert.DoesNotContain(await _world.ItemsAsync(result.RunId()), item => item.Action == RunItemAction.Failed);
        Assert.Null((await _world.FlowAsync(flowId)).CursorJson);
    }

    // Neither the database nor the captured logs hold the text.
    private void AssertNowhere(string text)
    {
        Assert.DoesNotContain(_world.Application.Logs.Entries, entry => entry.Message.Contains(text, StringComparison.Ordinal) || entry.Exception?.Message.Contains(text, StringComparison.Ordinal) == true);
        Assert.Equal(0L, SqliteFile.Scalar(_world.Directory.DatabasePath, $"SELECT (SELECT COUNT(*) FROM RunItems WHERE instr(COALESCE(ErrorCode, '') || COALESCE(Title, ''), '{text}') > 0) + (SELECT COUNT(*) FROM RetryItems WHERE instr(LastErrorCode, '{text}') > 0) + (SELECT COUNT(*) FROM Runs WHERE instr(COALESCE(Note, ''), '{text}') > 0)"));
    }
}

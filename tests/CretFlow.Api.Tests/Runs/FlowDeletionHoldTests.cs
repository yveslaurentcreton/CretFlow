using CretFlow.Api.Attention;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Runs;

// S-056: a deletion meets the holds of its flow as an answer to held removals does (S-055). A delete, "Keep the rest"
// and "Retry" claim the flow in RunProgress; a hold that is not a run (the stop-marker check, an answer, another
// claim) is waited for, up to FlowRunClaim.MaximumWait, after which the claim is taken; a run of the flow, or the
// removal of its mirrors, refuses at once with runInProgress, since a deletion never starts while either is under way.
// A hold that outlasts the wait refuses as during a run, with nothing changed. The claim is released however it ends.
public sealed class FlowDeletionHoldTests : IDisposable
{
    private readonly RunWorld _world = new();

    public void Dispose() => _world.Dispose();

    private RunProgress Progress => _world.Application.Services.GetRequiredService<RunProgress>();

    // The criterion: a delete that meets only a hold that is not a run, such as the stop-marker check's, is not refused
    // in the words of a run; it waits for the hold and is then applied.
    [Theory]
    [InlineData("keep")]
    [InlineData("remove")]
    public async Task Delete_MeetingOnlyAHoldThatIsNotARun_WaitsForItAndIsApplied(string mirrors)
    {
        // Arrange
        var choice = mirrors == "keep" ? DeletionChoice.Keep : DeletionChoice.Remove;
        var flowId = await MirroredFlowAsync(2);
        Assert.True(Progress.TryHold(flowId));

        // Act
        var deleting = DeleteAsync(flowId, choice);
        await WaitingAsync(flowId);
        var whileHeld = await _world.FlowAsync(flowId);
        Progress.Finish(flowId);
        var outcome = await deleting.WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(FlowState.Active, whileHeld.State);
        if (choice is DeletionChoice.Keep)
        {
            Assert.IsType<FlowDeletionOutcome.Deleted>(outcome);
            Assert.False(await _world.ReadAsync(database => database.Flows.AnyAsync(flow => flow.Id == flowId)));
        }
        else
        {
            Assert.Equal(2, Assert.IsType<FlowDeletionOutcome.RemovalStarted>(outcome).Remaining);
            Assert.Equal(FlowState.Deleting, (await _world.FlowAsync(flowId)).State);
        }

        Assert.False(Progress.IsActive(flowId));
    }

    // "Keep the rest" and "Retry" of a stuck removal meet such a hold the same way.
    [Theory]
    [InlineData("keepRest")]
    [InlineData("retry")]
    public async Task StuckRemoval_KeepTheRestOrRetryMeetingOnlyAHoldThatIsNotARun_WaitForItAndAreApplied(string action)
    {
        // Arrange
        var flowId = await StuckRemovalAsync();
        Assert.True(Progress.TryHold(flowId));

        // Act
        var acting = action == "keepRest" ? KeepRestAsync(flowId) : RetryAsync(flowId);
        await WaitingAsync(flowId);
        Progress.Finish(flowId);
        var outcome = await acting.WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);

        // Assert
        if (action == "keepRest")
        {
            Assert.IsType<FlowDeletionOutcome.Deleted>(outcome);
            Assert.False(await _world.ReadAsync(database => database.Flows.AnyAsync(flow => flow.Id == flowId)));
        }
        else
        {
            Assert.IsType<FlowDeletionOutcome.RemovalStarted>(outcome);
            Assert.False((await _world.FlowAsync(flowId)).IsDeletionStuck);
        }

        Assert.False(Progress.IsActive(flowId));
    }

    // A run of the flow is never waited for: the delete is refused at once, in the words of a run, and changes nothing.
    // Bounded: a delete that waited for the run would wait for ever here, since the run waits for the delete.
    [Fact]
    public async Task Delete_SentWhileARunOfTheFlowIsUnderWay_IsRefusedAtOnceAndChangesNothing()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(1);
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert("event-9", "Fabrikam review", RunWorld.At(15, 10)));
        FlowDeletionOutcome? duringRun = null;
        _world.Target.Script = async (_, _) =>
        {
            duringRun = await DeleteAsync(flowId, DeletionChoice.Keep).WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);
            return null;
        };

        // Act
        var run = await _world.RunAsync(flowId);

        // Assert
        Assert.IsType<FlowDeletionOutcome.RunInProgress>(duringRun);
        Assert.Equal(RunOutcome.Succeeded, Assert.IsType<RunExecution.Finished>(run).Outcome);
        Assert.Equal(FlowState.Active, (await _world.FlowAsync(flowId)).State);
        Assert.False(Progress.IsActive(flowId));
    }

    // Nor is the removal of the flow's mirrors: it writes to the target for as long as the mirrors take, and a deletion
    // of the flow, "Keep the rest" or "Retry" sent meanwhile is refused at once, as during a run.
    [Fact]
    public async Task Deletion_SentWhileTheRemovalOfTheMirrorsIsUnderWay_IsRefusedAtOnceAndTheRemovalGoesOn()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(2);
        await DeleteAsync(flowId, DeletionChoice.Remove);
        List<FlowDeletionOutcome> during = [];
        _world.Target.Script = async (_, number) =>
        {
            if (number == 3)
            {
                during.Add(await DeleteAsync(flowId, DeletionChoice.Keep).WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken));
                during.Add(await KeepRestAsync(flowId).WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken));
                during.Add(await RetryAsync(flowId).WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken));
            }

            return null;
        };

        // Act
        var end = await RemoveMirrorsAsync(flowId);

        // Assert
        Assert.Equal(3, during.Count);
        Assert.All(during, outcome => Assert.IsType<FlowDeletionOutcome.RunInProgress>(outcome));
        Assert.Equal(DeletionRunEnd.Deleted, end);
        Assert.False(Progress.IsActive(flowId));
    }

    // A hold that does not end within the wait: the delete is refused as during a run, changes nothing and claims
    // nothing, so no request waits for ever.
    [Fact]
    public async Task Delete_MeetingAHoldThatDoesNotEndInTime_IsRefusedAndChangesNothing()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(2);
        Assert.True(Progress.TryHold(flowId));

        // Act
        var deleting = DeleteAsync(flowId, DeletionChoice.Keep);
        await WaitingAsync(flowId);
        _world.Clock.Advance(FlowRunClaim.MaximumWait);
        var outcome = await deleting.WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<FlowDeletionOutcome.RunInProgress>(outcome);
        Assert.Equal(FlowState.Active, (await _world.FlowAsync(flowId)).State);
        Assert.Equal(2, (await _world.LinksAsync(flowId)).Count);
        Assert.Null(Progress.ActiveRunId(flowId));
        Assert.True(Progress.IsActive(flowId));
        Progress.Finish(flowId);
    }

    // After a deletion that waited, however it ended, the flow is not left claimed: here the flow went while the hold
    // lasted, so the delete finds nothing, and a run of another flow, as every later claim, is free to start.
    [Fact]
    public async Task Delete_WaitingForAHoldOfAFlowThatGoesMeanwhile_AnswersNotFoundAndLeavesNoClaim()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(1);
        Assert.True(Progress.TryHold(flowId));

        // Act
        var deleting = DeleteAsync(flowId, DeletionChoice.Keep);
        await WaitingAsync(flowId);
        await _world.ReadAsync(database => database.Flows.Where(flow => flow.Id == flowId).ExecuteDeleteAsync());
        Progress.Finish(flowId);
        var outcome = await deleting.WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<FlowDeletionOutcome.NotFound>(outcome);
        Assert.False(Progress.IsActive(flowId));
    }

    // A delete whose request is cancelled while it waits for a hold ends there: it claims nothing and changes nothing, and
    // the gate it waited under is free again, so the next delete is applied once the hold ends. Bounded: a wait that did
    // not end on the cancellation would wait for ever here, since the clock does not move.
    [Fact]
    public async Task Delete_CancelledWhileItWaitsForAHold_EndsWithoutAClaimAndLeavesTheGateFree()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(2);
        Assert.True(Progress.TryHold(flowId));
        using var request = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var deleting = SendDeleteAsync(flowId, DeletionChoice.Keep, request.Token);
        await WaitingAsync(flowId);

        // Act
        await request.CancelAsync();
        var cancelled = await Record.ExceptionAsync(() => deleting.WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken));
        var heldAfterTheCancel = Progress.Holder(flowId);
        var flowAfterTheCancel = await _world.FlowAsync(flowId);
        Progress.Finish(flowId);
        var next = await DeleteAsync(flowId, DeletionChoice.Keep).WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsAssignableFrom<OperationCanceledException>(cancelled);
        Assert.Equal((null, false), (heldAfterTheCancel?.RunId, heldAfterTheCancel?.Writes ?? true));
        Assert.Equal(FlowState.Active, flowAfterTheCancel.State);
        Assert.IsType<FlowDeletionOutcome.Deleted>(next);
        Assert.False(Progress.IsActive(flowId));
    }

    // The instance lease lost while a delete waits for a hold: once the hold ends, the delete is refused as on an instance
    // without the lease, and claims and changes nothing.
    [Fact]
    public async Task Delete_LeaseLostWhileItWaitsForAHold_IsRefusedAsInactiveAndClaimsNothing()
    {
        // Arrange
        var flowId = await MirroredFlowAsync(2);
        Assert.True(Progress.TryHold(flowId));
        var deleting = DeleteAsync(flowId, DeletionChoice.Remove);
        await WaitingAsync(flowId);

        // Act
        await _world.Application.Services.GetRequiredService<InstanceLeaseHolder>().ReleaseAsync(TestContext.Current.CancellationToken);
        Progress.Finish(flowId);
        var outcome = await deleting.WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<FlowDeletionOutcome.InstanceNotActive>(outcome);
        Assert.Equal(FlowState.Active, (await _world.FlowAsync(flowId)).State);
        Assert.Equal(2, (await _world.LinksAsync(flowId)).Count);
        Assert.False(Progress.IsActive(flowId));
    }

    // An active flow whose source has the given number of events, run once, so that it holds as many mirrors.
    private async Task<Guid> MirroredFlowAsync(int count)
    {
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", [.. Enumerable.Range(1, count).Select(number => SyntheticSource.Upsert($"event-{number}", $"Contoso sync {number}", RunWorld.At(14, 8 + number)))]);
        Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));
        Assert.Equal(count, (await _world.LinksAsync(flowId)).Count);
        return flowId;
    }

    // A flow whose removal stopped on a refused removal: Deleting, not due, with its item.
    private async Task<Guid> StuckRemovalAsync()
    {
        var flowId = await MirroredFlowAsync(2);
        Assert.IsType<FlowDeletionOutcome.RemovalStarted>(await DeleteAsync(flowId, DeletionChoice.Remove));
        _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Failed("synthetic.refused"));
        Assert.Equal(DeletionRunEnd.Stuck, await RemoveMirrorsAsync(flowId));
        _world.Target.Script = null;
        Assert.True((await _world.FlowAsync(flowId)).IsDeletionStuck);
        Assert.Single(await _world.ReadAsync(database => database.AttentionItems.AsNoTracking()
            .Where(item => item.SubjectId == flowId && item.Kind == AttentionKinds.FlowDeletionIncomplete && item.ResolvedAt == null)
            .ToListAsync()));
        return flowId;
    }

    // A deletion waiting for a hold of its flow says so in the log; the tests wait for that line before they release it.
    private Task WaitingAsync(Guid flowId) =>
        Eventually.WaitUntilAsync("a deletion waiting for its flow", () => _world.Application.Logs.Entries.Any(entry =>
            entry.Category == typeof(FlowRunClaim).FullName && entry.Message.Contains(flowId.ToString(), StringComparison.Ordinal) && entry.Message.Contains("waits", StringComparison.Ordinal)));

    private Task<FlowDeletionOutcome> DeleteAsync(Guid flowId, DeletionChoice choice) => SendDeleteAsync(flowId, choice, TestContext.Current.CancellationToken);

    // A delete with a request token of its own, which a test cancels.
    private async Task<FlowDeletionOutcome> SendDeleteAsync(Guid flowId, DeletionChoice choice, CancellationToken request)
    {
        await using var scope = _world.Application.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DeleteFlow>().ExecuteAsync(flowId, choice, request);
    }

    private async Task<FlowDeletionOutcome> RetryAsync(Guid flowId)
    {
        await using var scope = _world.Application.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DeleteFlow>().RetryAsync(flowId, TestContext.Current.CancellationToken);
    }

    private async Task<FlowDeletionOutcome> KeepRestAsync(Guid flowId)
    {
        await using var scope = _world.Application.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DeleteFlow>().KeepRemainingAsync(flowId, TestContext.Current.CancellationToken);
    }

    private async Task<DeletionRunEnd> RemoveMirrorsAsync(Guid flowId)
    {
        await using var scope = _world.Application.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DeletionRun>().ExecuteAsync(flowId, TestContext.Current.CancellationToken);
    }
}

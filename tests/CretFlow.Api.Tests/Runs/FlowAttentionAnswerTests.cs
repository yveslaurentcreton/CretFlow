using System.Net;
using CretFlow.Api.Attention;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Tests.Runs;

// S-054: an open attention item of a flow can always be answered, or it is closed. The actions of flow.removalsHeld,
// flow.itemFailed and flow.googleUsageLimit work for a disabled flow and leave it disabled, for an active flow and for a
// flow paused for another reason; the start of a removal closes them, since a flow being deleted answers none of them;
// flow.deletionIncomplete lives only while the flow is being deleted, where its actions work.
public sealed class FlowAttentionAnswerTests : IDisposable
{
    private readonly RunWorld _world = new();

    public void Dispose() => _world.Dispose();

    // The owner disabled the flow instead of deciding: the decision still works, and the flow stays disabled.
    [Theory]
    [InlineData("remove")]
    [InlineData("keep")]
    public async Task HeldRemovals_FlowDisabledWhileHeld_AreDecidedAndTheFlowStaysDisabled(string choice)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        await _world.ChangeFlowAsync(flowId, flow => flow.Disable());
        var dueBefore = (await _world.FlowAsync(flowId)).NextDueAt;

        // Act
        var status = await HeldRemovalsApi.AnswerAsync(browser, flowId, choice);

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Disabled, (PauseReason?)null, dueBefore, choice == "remove"), (flow.State, flow.PauseReason, flow.NextDueAt, flow.GuardWaivedForNextRun));
        var links = await _world.LinksAsync(flowId);
        Assert.Equal(choice == "keep" ? 30 : 0, links.Count(link => link.State == LinkState.Retired));
        Assert.Empty(await OpenItemsAsync(flowId));
    }

    // "Remove them" given while disabled is applied by the first run after the flow is enabled again.
    [Fact]
    public async Task HeldRemovals_RemoveWhileDisabledThenEnabled_TheNextRunRemovesThem()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        await _world.ChangeFlowAsync(flowId, flow => flow.Disable());
        Assert.Equal(HttpStatusCode.NoContent, await HeldRemovalsApi.AnswerAsync(browser, flowId, "remove"));
        Assert.Equal(HttpStatusCode.NoContent, await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/enable"));

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.Succeeded, result.Outcome);
        Assert.Empty(await _world.LinksAsync(flowId));
        Assert.Empty(_world.Target.Events);
        Assert.False((await _world.FlowAsync(flowId)).GuardWaivedForNextRun);
    }

    // "Remove them" given while disabled still covers only the removals that were held (S-025's review): after the flow
    // is enabled, a run whose snapshot also lacks more mirrors than the threshold beside them is held again, and
    // removes nothing.
    [Fact]
    public async Task HeldRemovals_RemoveWhileDisabledThenEnabled_NewRemovalsAboveTheThresholdAreHeldAgain()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await _world.ActiveFlowAsync();
        var events = Enumerable.Range(0, 60).Select(index => SyntheticSource.Upsert($"event-{index:000}", $"Contoso review {index}", RunWorld.At(11, 0).AddHours(index))).ToArray();
        _world.Source.Snapshot(null, "cursor-1", SnapshotReason.NoCursor, events);
        await _world.RunAsync(flowId);
        _world.Source.Snapshot("cursor-1", "cursor-2", SnapshotReason.Scheduled, events[30..]);
        Assert.Equal(RunOutcome.Held, Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId)).Outcome);
        await _world.ChangeFlowAsync(flowId, flow => flow.Disable());
        Assert.Equal(HttpStatusCode.NoContent, await HeldRemovalsApi.AnswerAsync(browser, flowId, "remove"));
        Assert.Equal(HttpStatusCode.NoContent, await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/enable"));
        _world.Source.Snapshot("cursor-1", "cursor-3", SnapshotReason.Scheduled);

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.Held, result.Outcome);
        Assert.Equal(60, (await _world.LinksAsync(flowId)).Count(link => link.State == LinkState.Active));
        Assert.Equal(60, _world.Target.Events.Count);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Paused, (PauseReason?)PauseReason.RemovalsHeld, false), (flow.State, flow.PauseReason, flow.GuardWaivedForNextRun));
        Assert.Equal(AttentionKinds.FlowRemovalsHeld, Assert.Single(await OpenItemsAsync(flowId)).Kind);
    }

    // Disabled and enabled again without a decision: the item is still open on an active flow, and still answered.
    [Fact]
    public async Task HeldRemovals_FlowDisabledAndEnabledWithoutADecision_AreDecidedAndTheFlowIsDueNow()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        await _world.ChangeFlowAsync(flowId, flow => flow.Disable());
        await _world.ChangeFlowAsync(flowId, flow => flow.Enable(_world.Clock.GetUtcNow().UtcDateTime));

        // Act
        var status = await HeldRemovalsApi.AnswerAsync(browser, flowId, "keep");

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Active, (DateTime?)_world.Clock.GetUtcNow().UtcDateTime), (flow.State, flow.NextDueAt));
        Assert.Empty(await OpenItemsAsync(flowId));
    }

    // Held, disabled, enabled, and then paused for the usage limit: both items are open, and each is answered while
    // the flow stays paused for the other.
    [Fact]
    public async Task HeldRemovals_FlowPausedForTheUsageLimitMeanwhile_AreDecidedAndTheFlowStaysPausedForIt()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        await _world.ChangeFlowAsync(flowId, flow => flow.Disable());
        await _world.ChangeFlowAsync(flowId, flow => flow.Enable(_world.Clock.GetUtcNow().UtcDateTime));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert("event-new", "Fabrikam planning", RunWorld.At(20, 10)));
        _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Stop(StopReason.GoogleQuota));
        await _world.RunAsync(flowId);
        Assert.Equal(2, (await OpenItemsAsync(flowId)).Count);

        // Act
        var status = await HeldRemovalsApi.AnswerAsync(browser, flowId, "remove");

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Paused, (PauseReason?)PauseReason.GoogleQuota, true), (flow.State, flow.PauseReason, flow.GuardWaivedForNextRun));
        Assert.Equal([AttentionKinds.FlowGoogleUsageLimit], (await OpenItemsAsync(flowId)).Select(item => item.Kind));
    }

    // The usage-limit item of a flow the owner disabled: "Resume" resolves it, and the flow stays disabled.
    [Fact]
    public async Task Resume_FlowDisabledWhilePausedForTheUsageLimit_ResolvesItsItemAndTheFlowStaysDisabled()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await PausedForTheUsageLimitAsync();
        await _world.ChangeFlowAsync(flowId, flow => flow.Disable());
        var dueBefore = (await _world.FlowAsync(flowId)).NextDueAt;

        // Act
        var status = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/resume");

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Disabled, dueBefore), (flow.State, flow.NextDueAt));
        Assert.Empty(await OpenItemsAsync(flowId));
    }

    // Disabled and enabled again: the item is still open on an active flow; "Resume" resolves it and makes it due now.
    [Fact]
    public async Task Resume_FlowDisabledAndEnabledAfterTheUsageLimit_ResolvesItsItemAndMakesTheFlowDueNow()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await PausedForTheUsageLimitAsync();
        await _world.ChangeFlowAsync(flowId, flow => flow.Disable());
        await _world.ChangeFlowAsync(flowId, flow => flow.Enable(_world.Clock.GetUtcNow().UtcDateTime));

        // Act
        var status = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/resume");

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Active, (DateTime?)_world.Clock.GetUtcNow().UtcDateTime), (flow.State, flow.NextDueAt));
        Assert.Empty(await OpenItemsAsync(flowId));
    }

    // Abandoned items of a disabled flow are tried again, and the flow stays disabled (as built by S-026).
    [Fact]
    public async Task RetryItems_FlowDisabled_ResolvesItsItemAndTheFlowStaysDisabled()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await WithAbandonedItemAsync();
        await _world.ChangeFlowAsync(flowId, flow => flow.Disable());

        // Act
        var status = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/retry-items/retry");

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Equal(FlowState.Disabled, (await _world.FlowAsync(flowId)).State);
        Assert.Empty(await OpenItemsAsync(flowId));
    }

    // The removal of the mirrors closes the flow's items: none of their actions is open to a flow being deleted. The
    // items of other flows stay.
    [Fact]
    public async Task Delete_RemoveOnAFlowWithOpenItems_ClosesThemAndLeavesOtherFlowsItems()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        await _world.ChangeFlowAsync(flowId, flow => flow.Disable());
        var otherId = await PausedForTheUsageLimitAsync("Fabrikam mirror");
        Assert.Single(await OpenItemsAsync(flowId));

        // Act
        var status = await browser.StatusAsync(HttpMethod.Delete, $"/api/flows/{flowId}", new { mirrors = "remove" });

        // Assert
        Assert.Equal(HttpStatusCode.Accepted, status);
        Assert.Equal(FlowState.Deleting, (await _world.FlowAsync(flowId)).State);
        Assert.Empty(await OpenItemsAsync(flowId));
        Assert.Single(await OpenItemsAsync(otherId));
        foreach (var action in new[] { "resume", "retry-items/retry" })
        {
            Assert.Equal(HttpStatusCode.Conflict, await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/{action}"));
        }

        // The held links are still marked, and naming them changes nothing for a flow being deleted.
        var held = (await _world.LinksAsync(flowId)).Where(link => link.HeldForRemovalAt is not null).Select(link => link.Id).ToList();
        foreach (var choice in new[] { "remove", "keep" })
        {
            using var response = await HeldRemovalsApi.SendAsync(browser, flowId, choice, held);
            Assert.Equal((HttpStatusCode.Conflict, "nothingHeld", 30), (response.StatusCode, await HeldRemovalsApi.ReasonAsync(response), held.Count));
        }
    }

    // Every kind is closed by the start of the removal, not only the held removals.
    [Theory]
    [InlineData("usageLimit")]
    [InlineData("itemFailed")]
    public async Task Delete_RemoveOnAFlowWithAnItemOfAnotherKind_ClosesIt(string kind)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = kind == "usageLimit" ? await PausedForTheUsageLimitAsync() : await WithAbandonedItemAsync();

        // Act
        var status = await browser.StatusAsync(HttpMethod.Delete, $"/api/flows/{flowId}", new { mirrors = "remove" });

        // Assert
        Assert.Equal(HttpStatusCode.Accepted, status);
        Assert.Empty(await OpenItemsAsync(flowId));
    }

    // A flow with nothing held and no open item has still nothing to decide, and an active flow nothing to resume.
    [Fact]
    public async Task Answers_ActiveFlowWithoutAnItem_StayRefused()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await _world.ActiveFlowAsync();

        // Act
        var held = await HeldRemovalsApi.AnswerAsync(browser, flowId, "keep");
        var resume = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/resume");

        // Assert
        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.Conflict), (held, resume));
        Assert.Equal(FlowState.Active, (await _world.FlowAsync(flowId)).State);
    }

    // An active flow with 30 mirrors whose snapshot then lacks all of them: held, paused, one open item.
    private async Task<Guid> HeldAsync()
    {
        var flowId = await _world.ActiveFlowAsync();
        var events = Enumerable.Range(0, 30).Select(index => SyntheticSource.Upsert($"event-{index:000}", $"Contoso review {index}", RunWorld.At(11, 0).AddHours(index))).ToArray();
        _world.Source.Snapshot(null, "cursor-1", SnapshotReason.NoCursor, events);
        await _world.RunAsync(flowId);
        _world.Source.Snapshot("cursor-1", "cursor-2", SnapshotReason.Scheduled);
        Assert.Equal(RunOutcome.Held, Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId)).Outcome);
        Assert.Equal(AttentionKinds.FlowRemovalsHeld, Assert.Single(await OpenItemsAsync(flowId)).Kind);
        return flowId;
    }

    private async Task<Guid> PausedForTheUsageLimitAsync(string name = "Contoso mirror")
    {
        var flowId = await _world.ActiveFlowAsync(name);
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));
        _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Stop(StopReason.GoogleQuota));
        await _world.RunAsync(flowId);
        _world.Target.Script = null;
        Assert.Equal(AttentionKinds.FlowGoogleUsageLimit, Assert.Single(await OpenItemsAsync(flowId)).Kind);
        return flowId;
    }

    private async Task<Guid> WithAbandonedItemAsync()
    {
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));
        _world.Source.ReadOne = key => SyntheticSource.Upsert(key, "Contoso planning", RunWorld.At(14, 10));
        _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Failed("google.503"));
        for (var attempt = 1; attempt <= RetryItem.MaximumAttempts; attempt++)
        {
            await _world.RunAsync(flowId);
            _world.Clock.Advance(TimeSpan.FromHours(1));
        }

        _world.Target.Script = null;
        Assert.Equal(AttentionKinds.FlowItemFailed, Assert.Single(await OpenItemsAsync(flowId)).Kind);
        return flowId;
    }

    private Task<List<AttentionItem>> OpenItemsAsync(Guid flowId) =>
        _world.ReadAsync(database => database.AttentionItems.AsNoTracking()
            .Where(item => item.SubjectKind == AttentionSubjectKinds.Flow && item.SubjectId == flowId && item.ResolvedAt == null)
            .ToListAsync(TestContext.Current.CancellationToken));
}

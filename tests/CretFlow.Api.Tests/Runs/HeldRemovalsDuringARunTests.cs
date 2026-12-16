using System.Net;
using CretFlow.Api.Attention;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Runs;

// S-055: an answer to held removals and the other writers of the same flow at the same moment. The answer compares the
// links it names with the links marked held, then saves under the flow's version; each test acts between the two, or
// while a run is applying its batch, and checks that the answer acts on the links it named and on no others.
public sealed class HeldRemovalsDuringARunTests : IDisposable
{
    private readonly BeforeSave _beforeSave = new();
    private readonly RunWorld _world;

    public HeldRemovalsDuringARunTests()
    {
        _world = new RunWorld(application => application.WithServices(services =>
            services.AddScoped<IUnitOfWork>(provider => new ObservedUnitOfWork(_beforeSave, provider.GetRequiredService<CretFlowDbContext>()))));
    }

    public void Dispose() => _world.Dispose();

    // The known limit: an active flow can have an open item for held removals (held, then disabled and enabled without a
    // decision), and its run may be updating the mirror of a held link whose event came back while "Keep them" is
    // answered. The link is retired with the others, its mirror stays as the run wrote it, and the event's next change
    // follows it again: the same link, one mirror, nothing removed.
    [Fact]
    public async Task KeepThem_AnsweredWhileARunUpdatesAShownLinkWhoseEventCameBack_RetiresItAndItsNextChangeFollowsItAgain()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldThenEnabledAsync();
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);
        _world.Source.Batch("cursor-1", "cursor-3", SyntheticSource.Upsert("event-000", "Contoso review 0, moved", RunWorld.At(11, 0).AddMinutes(30)));
        HttpStatusCode? kept = null;
        _world.AtHook = async (hook, _) =>
        {
            if (hook is RunHook.AfterTargetWrite && kept is null)
            {
                using var response = await HeldRemovalsApi.SendAsync(browser, flowId, "keep", shown);
                kept = response.StatusCode;
            }
        };

        // Act
        var first = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));
        var afterTheAnswer = await _world.LinksAsync(flowId);
        _world.AtHook = null;
        _world.Source.Batch("cursor-3", "cursor-4", SyntheticSource.Upsert("event-000", "Contoso review 0, moved again", RunWorld.At(11, 0).AddHours(1)));
        var requests = _world.Target.Requests.Count;
        var next = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal((HttpStatusCode.NoContent, RunOutcome.Succeeded, RunOutcome.Succeeded), (kept, first.Outcome, next.Outcome));
        Assert.Equal(30, afterTheAnswer.Count(link => link.State == LinkState.Retired));
        Assert.Equal(RunWorld.At(11, 0).AddMinutes(30), afterTheAnswer.Single(link => link.SourceKey == "event-000").StartUtc);
        var links = await _world.LinksAsync(flowId);
        var followed = links.Single(link => link.SourceKey == "event-000");
        Assert.Equal((afterTheAnswer.Single(link => link.SourceKey == "event-000").Id, LinkState.Active, (DateTime?)null), (followed.Id, followed.State, followed.HeldForRemovalAt));
        Assert.Equal(RunWorld.At(11, 0).AddHours(1), followed.StartUtc);
        Assert.Equal(0, followed.Generation);
        Assert.Equal(29, links.Count(link => link.State == LinkState.Retired));
        Assert.Equal(30, _world.Target.Events.Count);
        Assert.Equal(1, _world.Target.Requests.Count - requests);
        Assert.DoesNotContain(_world.Target.Requests, request => request.Event is null);
        Assert.Empty(await OpenItemsAsync());
    }

    // "Remove them" while a run of the active flow applies removals its own guard allowed, some of the shown links among
    // them. That run was not waived, so its end leaves the waiver set while it releases every mark. The waiver approves
    // only links that are marked held: the next run's 25 new removals, of links nobody was shown, are held again, and
    // nothing of them reaches the target.
    [Fact]
    public async Task RemoveThem_AnsweredWhileARunRemovesSomeOfTheShownLinks_NeverRemovesALinkThatWasNotShown()
    {
        // Arrange: 60 mirrors; a snapshot lacks the first 30, which are held; the flow is disabled and enabled again.
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await _world.ActiveFlowAsync();
        var events = Enumerable.Range(0, 60).Select(index => SyntheticSource.Upsert($"event-{index:000}", $"Contoso review {index}", RunWorld.At(11, 0).AddHours(index))).ToArray();
        _world.Source.Snapshot(null, "cursor-1", SnapshotReason.NoCursor, events);
        Assert.Equal(RunOutcome.Succeeded, Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId)).Outcome);
        _world.Source.Snapshot("cursor-1", "cursor-2", SnapshotReason.Scheduled, events[30..]);
        Assert.Equal(RunOutcome.Held, Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId)).Outcome);
        await _world.ChangeFlowAsync(flowId, flow => flow.Disable());
        await _world.ChangeFlowAsync(flowId, flow => flow.Enable(_world.Clock.GetUtcNow().UtcDateTime));
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);
        _world.Source.Batch("cursor-1", "cursor-3", [.. Enumerable.Range(0, 10).Select(index => (SourceItem)new SourceRemoval($"event-{index:000}"))]);
        HttpStatusCode? removed = null;
        _world.AtHook = async (hook, _) =>
        {
            if (hook is RunHook.AfterTargetWrite && removed is null)
            {
                using var response = await HeldRemovalsApi.SendAsync(browser, flowId, "remove", shown);
                removed = response.StatusCode;
            }
        };
        var racing = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));
        _world.AtHook = null;
        var waiverAfterTheRace = (await _world.FlowAsync(flowId)).GuardWaivedForNextRun;
        _world.Source.Batch("cursor-3", "cursor-4", [.. Enumerable.Range(30, 25).Select(index => (SourceItem)new SourceRemoval($"event-{index:000}"))]);
        var requests = _world.Target.Requests.Count;

        // Act
        var next = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal((HttpStatusCode.NoContent, RunOutcome.Succeeded, true), (removed, racing.Outcome, waiverAfterTheRace));
        Assert.Equal(RunOutcome.Held, next.Outcome);
        Assert.Equal(requests, _world.Target.Requests.Count);
        var links = await _world.LinksAsync(flowId);
        Assert.Equal(50, links.Count);
        Assert.All(Enumerable.Range(30, 25), index => Assert.True(_world.Target.Events.ContainsKey($"event-{index:000}")));
        Assert.Equal(Enumerable.Range(30, 25).Select(index => $"event-{index:000}"), links.Where(link => link.HeldForRemovalAt is not null).Select(link => link.SourceKey));
        Assert.DoesNotContain(links, link => link.HeldForRemovalAt is not null && shown.Contains(link.Id));
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Paused, (PauseReason?)PauseReason.RemovalsHeld, false), (flow.State, flow.PauseReason, flow.GuardWaivedForNextRun));
    }

    // The owner starts the removal of the flow between the answer's read of the held links and its save. The answer
    // loses its save, finds a flow being deleted, and changes nothing: no link is retired, no waiver is set, nothing is
    // sent to the target, and the removal goes on.
    [Theory]
    [InlineData("remove")]
    [InlineData("keep")]
    public async Task HeldRemovals_FlowRemovalStartedBetweenTheAnswersReadAndItsSave_AnswersNothingHeldAndChangesNothing(string choice)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);
        var requests = _world.Target.Requests.Count;
        HttpStatusCode? removal = null;
        _beforeSave.Once(async () =>
        {
            using var response = await browser.SendAsync(HttpMethod.Delete, $"/api/flows/{flowId}", new { mirrors = "remove" });
            removal = response.StatusCode;
        });

        // Act
        using var answer = await HeldRemovalsApi.SendAsync(browser, flowId, choice, shown);

        // Assert
        Assert.Equal(HttpStatusCode.Accepted, removal);
        Assert.Equal((HttpStatusCode.Conflict, "nothingHeld"), (answer.StatusCode, await HeldRemovalsApi.ReasonAsync(answer)));
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Deleting, false), (flow.State, flow.GuardWaivedForNextRun));
        Assert.DoesNotContain(await _world.LinksAsync(flowId), link => link.State == LinkState.Retired);
        Assert.Empty(await OpenItemsAsync());
        Assert.Equal(requests, _world.Target.Requests.Count);
    }

    // The start of a removal closes the flow's items (S-054), so no writer leaves a flow being deleted with an open item
    // for held removals. The answer refuses such a flow on its own all the same, and changes nothing.
    [Theory]
    [InlineData("remove")]
    [InlineData("keep")]
    public async Task HeldRemovals_FlowBeingDeletedWithItsItemStillOpen_AnswerNothingHeldAndChangeNothing(string choice)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);
        await _world.ChangeFlowAsync(flowId, flow => flow.StartDeleting(DeletionChoice.Remove));

        // Act
        using var answer = await HeldRemovalsApi.SendAsync(browser, flowId, choice, shown);

        // Assert
        Assert.Equal((HttpStatusCode.Conflict, "nothingHeld"), (answer.StatusCode, await HeldRemovalsApi.ReasonAsync(answer)));
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Deleting, false), (flow.State, flow.GuardWaivedForNextRun));
        var links = await _world.LinksAsync(flowId);
        Assert.Equal((0, 30), (links.Count(link => link.State == LinkState.Retired), links.Count(link => link.HeldForRemovalAt is not null)));
        Assert.Equal(AttentionKinds.FlowRemovalsHeld, Assert.Single(await OpenItemsAsync()).Kind);
    }

    // The owner disables the flow between the answer's read and its save, as from a second window. The answer loses its
    // save, compares again with the same marks, and is applied to the links it named; the flow stays disabled.
    [Theory]
    [InlineData("remove")]
    [InlineData("keep")]
    public async Task HeldRemovals_FlowDisabledBetweenTheAnswersReadAndItsSave_AreAppliedToTheShownLinksAndTheFlowStaysDisabled(string choice)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);
        HttpStatusCode? disabled = null;
        _beforeSave.Once(async () => disabled = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/disable"));

        // Act
        using var answer = await HeldRemovalsApi.SendAsync(browser, flowId, choice, shown);

        // Assert
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent), (disabled, answer.StatusCode));
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Disabled, (PauseReason?)null, choice == "remove"), (flow.State, flow.PauseReason, flow.GuardWaivedForNextRun));
        var links = await _world.LinksAsync(flowId);
        Assert.Equal(choice == "keep" ? shown.Order() : [], links.Where(link => link.State == LinkState.Retired).Select(link => link.Id).Order());
        Assert.Equal(choice == "keep" ? 0 : 30, links.Count(link => link.HeldForRemovalAt is not null));
        Assert.Empty(await OpenItemsAsync());
    }

    // Two answers at once, from two windows: the one saved first stands, and the other loses its save, finds the decision
    // made, and changes nothing.
    [Theory]
    [InlineData("remove", "keep")]
    [InlineData("keep", "remove")]
    public async Task HeldRemovals_AnotherAnswerSavedBetweenTheAnswersReadAndItsSave_TheLaterAnswerChangesNothing(string later, string first)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);
        HttpStatusCode? firstStatus = null;
        _beforeSave.Once(async () =>
        {
            using var response = await HeldRemovalsApi.SendAsync(browser, flowId, first, shown);
            firstStatus = response.StatusCode;
        });

        // Act
        using var answer = await HeldRemovalsApi.SendAsync(browser, flowId, later, shown);

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, firstStatus);
        Assert.Equal((HttpStatusCode.Conflict, "nothingHeld"), (answer.StatusCode, await HeldRemovalsApi.ReasonAsync(answer)));
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Active, first == "remove"), (flow.State, flow.GuardWaivedForNextRun));
        Assert.Equal(first == "keep" ? 30 : 0, (await _world.LinksAsync(flowId)).Count(link => link.State == LinkState.Retired));
        Assert.Empty(await OpenItemsAsync());
    }

    // An active flow with 30 mirrors whose snapshot then lacks all of them: held, paused, one open item.
    private async Task<Guid> HeldAsync()
    {
        var flowId = await _world.ActiveFlowAsync();
        var events = Enumerable.Range(0, 30).Select(index => SyntheticSource.Upsert($"event-{index:000}", $"Contoso review {index}", RunWorld.At(11, 0).AddHours(index))).ToArray();
        _world.Source.Snapshot(null, "cursor-1", SnapshotReason.NoCursor, events);
        Assert.Equal(RunOutcome.Succeeded, Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId)).Outcome);
        _world.Source.Snapshot("cursor-1", "cursor-2", SnapshotReason.Scheduled);
        Assert.Equal(RunOutcome.Held, Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId)).Outcome);
        return flowId;
    }

    // The same flow, then disabled and enabled again without a decision: active, its 30 links still marked, its item open.
    private async Task<Guid> HeldThenEnabledAsync()
    {
        var flowId = await HeldAsync();
        await _world.ChangeFlowAsync(flowId, flow => flow.Disable());
        await _world.ChangeFlowAsync(flowId, flow => flow.Enable(_world.Clock.GetUtcNow().UtcDateTime));
        Assert.Equal(FlowState.Active, (await _world.FlowAsync(flowId)).State);
        Assert.Equal(30, (await _world.LinksAsync(flowId)).Count(link => link.HeldForRemovalAt is not null));
        Assert.Equal(AttentionKinds.FlowRemovalsHeld, Assert.Single(await OpenItemsAsync()).Kind);
        return flowId;
    }

    private Task<List<AttentionItem>> OpenItemsAsync() =>
        _world.ReadAsync(database => database.AttentionItems.AsNoTracking().Where(item => item.ResolvedAt == null).ToListAsync());

    // What another writer does right before the next save of any unit of work, once.
    private sealed class BeforeSave
    {
        private Func<Task>? _act;

        public void Once(Func<Task> act) => _act = act;

        public Task ActAsync() => Interlocked.Exchange(ref _act, null) is { } act ? act() : Task.CompletedTask;
    }

    private sealed class ObservedUnitOfWork(BeforeSave beforeSave, IUnitOfWork database) : IUnitOfWork
    {
        public async Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            await beforeSave.ActAsync();
            return await database.SaveChangesAsync(cancellationToken);
        }

        public void DiscardChanges() => database.DiscardChanges();
    }
}

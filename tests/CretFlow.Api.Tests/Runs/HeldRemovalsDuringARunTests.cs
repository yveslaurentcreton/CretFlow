using System.Net;
using System.Text.Json;
using CretFlow.Api.Attention;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Runs;

// S-055: an answer to held removals does not cross a run, and meets the other writers of its flow one at a time. The
// answer claims the flow in RunProgress for its read, its comparison and its save, as the deletion of a flow does: while
// a run of the flow is under way it is refused with 409 runInProgress and changes nothing; a hold that is not a run (the
// stop-marker check, another answer, a deletion that starts) makes it wait. The claim is released whatever the answer
// ends with, so the next run starts.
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

    private RunProgress Progress => _world.Application.Services.GetRequiredService<RunProgress>();

    // The criterion: sent while a run of the flow is under way, both answers are refused, change no link, send nothing to
    // the target and leave the item open; sent again after the run has ended, they are applied. The run here reads its
    // source and stops on a spent throttle budget, so it keeps its cursor and the held removals wait as before.
    [Theory]
    [InlineData("remove")]
    [InlineData("keep")]
    public async Task HeldRemovals_SentWhileARunOfTheFlowIsUnderWay_AnswerRunInProgressAndAreAppliedWhenSentAgainAfterTheRun(string choice)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldThenEnabledAsync();
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);
        _world.Source.Answer("cursor-1", new TriggerResult.Stop(StopReason.ThrottleBudgetSpent));
        var before = await StoredAsync(flowId);
        var requests = _world.Target.Requests.Count;
        HttpStatusCode? during = null;
        string? reason = null;
        string? storedDuring = null;
        _world.Source.DuringRead = async _ =>
        {
            if (during is null)
            {
                // Bounded: an answer that waited for the run would wait for ever, since the run waits for it here.
                using var response = await HeldRemovalsApi.SendAsync(browser, flowId, choice, shown).WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);
                (during, reason) = (response.StatusCode, await HeldRemovalsApi.ReasonAsync(response));
                storedDuring = await StoredAsync(flowId);
            }
        };

        // Act
        var run = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));
        _world.Source.DuringRead = null;
        var heldAfterTheRun = (await _world.LinksAsync(flowId)).Count(link => link.HeldForRemovalAt is not null);
        var openAfterTheRun = await OpenItemsAsync();
        using var again = await HeldRemovalsApi.SendAsync(browser, flowId, choice, shown);

        // Assert
        Assert.Equal((HttpStatusCode.Conflict, "runInProgress"), (during, reason));
        Assert.Equal(before, storedDuring);
        Assert.Equal(RunOutcome.Throttled, run.Outcome);
        Assert.Equal(requests, _world.Target.Requests.Count);
        Assert.Equal(30, heldAfterTheRun);
        Assert.Equal(AttentionKinds.FlowRemovalsHeld, Assert.Single(openAfterTheRun).Kind);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal(choice == "remove", flow.GuardWaivedForNextRun);
        Assert.Equal(choice == "keep" ? 30 : 0, (await _world.LinksAsync(flowId)).Count(link => link.State == LinkState.Retired));
        Assert.Empty(await OpenItemsAsync());
        Assert.False(Progress.IsActive(flowId));
    }

    // A run of the active flow applies removals its own guard allowed, held links among them, while "Keep them" is sent:
    // the answer comes while the first of those removals is on its way to the target. It is refused, so no answer says
    // that a mirror the run removes was kept; the run's end then releases the marks and resolves the item, as for any
    // run that moved its cursor.
    [Fact]
    public async Task KeepThem_SentWhileARunRemovesOneOfTheShownLinks_IsRefusedAndKeepsNothingTheRunRemoves()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldThenEnabledAsync();
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);
        _world.Source.Batch("cursor-1", "cursor-3", [.. Enumerable.Range(0, 10).Select(index => (SourceItem)new SourceRemoval($"event-{index:000}"))]);
        HttpStatusCode? kept = null;
        string? reason = null;
        _world.AtHook = async (hook, _) =>
        {
            if (hook is RunHook.AfterTargetWrite && kept is null)
            {
                using var response = await HeldRemovalsApi.SendAsync(browser, flowId, "keep", shown).WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);
                (kept, reason) = (response.StatusCode, await HeldRemovalsApi.ReasonAsync(response));
            }
        };

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal((HttpStatusCode.Conflict, "runInProgress"), (kept, reason));
        Assert.Equal(RunOutcome.Succeeded, result.Outcome);
        var links = await _world.LinksAsync(flowId);
        Assert.Equal(20, links.Count);
        Assert.DoesNotContain(links, link => link.State == LinkState.Retired || link.HeldForRemovalAt is not null);
        Assert.Equal(20, _world.Target.Events.Count);
        Assert.Empty(await OpenItemsAsync());
    }

    // The same moment for a held link whose event came back changed: the run is updating its mirror. The answer is
    // refused, so the link is not retired and the run follows it as before.
    [Fact]
    public async Task KeepThem_SentWhileARunUpdatesAShownLinkWhoseEventCameBack_IsRefusedAndTheLinkStaysFollowed()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldThenEnabledAsync();
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);
        _world.Source.Batch("cursor-1", "cursor-3", SyntheticSource.Upsert("event-000", "Contoso review 0, moved", RunWorld.At(11, 0).AddMinutes(30)));
        HttpStatusCode? kept = null;
        string? reason = null;
        _world.AtHook = async (hook, _) =>
        {
            if (hook is RunHook.AfterTargetWrite && kept is null)
            {
                using var response = await HeldRemovalsApi.SendAsync(browser, flowId, "keep", shown).WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);
                (kept, reason) = (response.StatusCode, await HeldRemovalsApi.ReasonAsync(response));
            }
        };

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal((HttpStatusCode.Conflict, "runInProgress"), (kept, reason));
        Assert.Equal(RunOutcome.Succeeded, result.Outcome);
        var links = await _world.LinksAsync(flowId);
        Assert.DoesNotContain(links, link => link.State == LinkState.Retired);
        var followed = links.Single(link => link.SourceKey == "event-000");
        Assert.Equal((LinkState.Active, (DateTime?)null, RunWorld.At(11, 0).AddMinutes(30)), (followed.State, followed.HeldForRemovalAt, followed.StartUtc));
        Assert.Empty(await OpenItemsAsync());
    }

    // The second criterion's other half: the stop-marker check holds a flow for a moment every minute. An answer that
    // meets only such a hold waits for it and is then applied.
    [Theory]
    [InlineData("remove")]
    [InlineData("keep")]
    public async Task HeldRemovals_MeetingOnlyTheStopMarkerChecksHold_WaitForItAndAreApplied(string choice)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);
        var before = await StoredAsync(flowId);
        Assert.True(Progress.TryHold(flowId));

        // Act
        var sent = HeldRemovalsApi.SendAsync(browser, flowId, choice, shown);
        await WaitingAsync(flowId);
        var storedWhileHeld = await StoredAsync(flowId);
        Progress.Finish(flowId);
        using var answer = await sent.WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(before, storedWhileHeld);
        Assert.Equal(HttpStatusCode.NoContent, answer.StatusCode);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Active, choice == "remove"), (flow.State, flow.GuardWaivedForNextRun));
        Assert.Equal(choice == "keep" ? 30 : 0, (await _world.LinksAsync(flowId)).Count(link => link.State == LinkState.Retired));
        Assert.Empty(await OpenItemsAsync());
        Assert.False(Progress.IsActive(flowId));
    }

    // A hold that does not end within the answer's wait: the answer is refused as during a run and changes nothing, so
    // no request waits for ever.
    [Fact]
    public async Task HeldRemovals_MeetingAHoldThatDoesNotEndInTime_AreRefusedAndChangeNothing()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);
        var before = await StoredAsync(flowId);
        Assert.True(Progress.TryHold(flowId));

        // Act
        var sent = HeldRemovalsApi.SendAsync(browser, flowId, "keep", shown);
        await WaitingAsync(flowId);
        _world.Clock.Advance(ResolveHeldRemovals.MaximumWait);
        using var answer = await sent.WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal((HttpStatusCode.Conflict, "runInProgress"), (answer.StatusCode, await HeldRemovalsApi.ReasonAsync(answer)));
        Assert.Equal(before, await StoredAsync(flowId));
        Assert.True(Progress.IsActive(flowId));
        Progress.Finish(flowId);
    }

    // The other criterion: the claim is released whatever the answer ends with (applied, refused because other links are
    // held, failed with an exception, cancelled with its request), so the next run of the flow starts.
    [Theory]
    [InlineData("applied")]
    [InlineData("refused")]
    [InlineData("failed")]
    [InlineData("cancelled")]
    public async Task HeldRemovals_AnAnswerThatEnds_ReleasesTheFlowSoThatTheNextRunStarts(string end)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldThenEnabledAsync();
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);
        using var cancellation = new CancellationTokenSource();
        if (end == "failed")
        {
            _beforeSave.Once(() => throw new InvalidOperationException("A save that fails for a reason of its own."));
        }
        else if (end == "cancelled")
        {
            _beforeSave.Once(async () => await cancellation.CancelAsync());
        }

        // Act
        Exception? thrown = null;
        HttpStatusCode? status = null;
        if (end == "cancelled")
        {
            await using var scope = _world.Application.Services.CreateAsyncScope();
            thrown = await Record.ExceptionAsync(() => scope.ServiceProvider.GetRequiredService<ResolveHeldRemovals>().ExecuteAsync(flowId, HeldRemovalsChoice.Keep, shown, cancellation.Token));
        }
        else
        {
            using var response = await HeldRemovalsApi.SendAsync(browser, flowId, "keep", end == "refused" ? shown.Skip(1).ToList() : shown);
            status = response.StatusCode;
        }

        var claimedAfterTheAnswer = Progress.IsActive(flowId);
        var next = await _world.RunAsync(flowId);

        // Assert
        Assert.Equal(
            end switch
            {
                "applied" => HttpStatusCode.NoContent,
                "refused" => HttpStatusCode.Conflict,
                "failed" => HttpStatusCode.InternalServerError,
                _ => (HttpStatusCode?)null,
            },
            status);
        if (end == "cancelled")
        {
            Assert.IsAssignableFrom<OperationCanceledException>(thrown);
        }

        Assert.False(claimedAfterTheAnswer);
        Assert.IsType<RunExecution.Finished>(next);
        Assert.Equal(end == "applied" ? 30 : 0, (await _world.LinksAsync(flowId)).Count(link => link.State == LinkState.Retired));
    }

    // "Run now" and the scheduler while an answer holds the flow: neither starts a run then; once the answer is saved,
    // both do, and the flow the answer made due runs.
    [Fact]
    public async Task RunNowAndTheSchedule_WhileAnAnswerHoldsTheFlow_StartNoRunUntilTheAnswerIsSaved()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldThenEnabledAsync();
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);
        var runsBefore = (await _world.RunsAsync(flowId)).Count;
        string? runNowDuring = null;
        var runsDuring = -1;
        _beforeSave.Once(async () =>
        {
            using (var refused = await browser.SendAsync(HttpMethod.Post, $"/api/flows/{flowId}/run"))
            {
                runNowDuring = $"{(int)refused.StatusCode} {await HeldRemovalsApi.ReasonAsync(refused)}";
            }

            await _world.TickAsync();
            await _world.RunsEndedAsync();
            runsDuring = (await _world.RunsAsync(flowId)).Count;
        });

        // Act
        using var answer = await HeldRemovalsApi.SendAsync(browser, flowId, "keep", shown);
        await _world.TickAsync();
        await _world.RunsEndedAsync();

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, answer.StatusCode);
        Assert.Equal(("409 runInProgress", runsBefore), (runNowDuring, runsDuring));
        Assert.Equal(runsBefore + 1, (await _world.RunsAsync(flowId)).Count);
        Assert.False(Progress.IsActive(flowId));
    }

    // Two answers at the same moment, from two windows: the second waits while the first holds the flow, then finds the
    // decision made and changes nothing.
    [Theory]
    [InlineData("keep", "remove")]
    [InlineData("remove", "keep")]
    public async Task HeldRemovals_TwoAnswersAtTheSameMoment_TheSecondWaitsForTheFirstAndChangesNothing(string first, string second)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);
        var firstSaving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var letFirstSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _beforeSave.Once(async () =>
        {
            firstSaving.SetResult();
            await letFirstSave.Task;
        });

        // Act
        var firstSent = HeldRemovalsApi.SendAsync(browser, flowId, first, shown);
        await firstSaving.Task.WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);
        var secondSent = HeldRemovalsApi.SendAsync(browser, flowId, second, shown);
        await WaitingAsync(flowId);
        letFirstSave.SetResult();
        using var firstAnswer = await firstSent.WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);
        using var secondAnswer = await secondSent.WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, firstAnswer.StatusCode);
        Assert.Equal((HttpStatusCode.Conflict, "nothingHeld"), (secondAnswer.StatusCode, await HeldRemovalsApi.ReasonAsync(secondAnswer)));
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Active, first == "remove"), (flow.State, flow.GuardWaivedForNextRun));
        Assert.Equal(first == "keep" ? 30 : 0, (await _world.LinksAsync(flowId)).Count(link => link.State == LinkState.Retired));
        Assert.Empty(await OpenItemsAsync());
        Assert.False(Progress.IsActive(flowId));
    }

    // The owner starts the removal of the flow while an answer holds it: the deletion claims the flow as the answer does,
    // and since the answer is no run, the deletion waits for it (S-056). The answer is applied first, and then the
    // removal starts.
    [Fact]
    public async Task Delete_StartedWhileAnAnswerHoldsTheFlow_WaitsForTheAnswerWhichIsAppliedAndThenStarts()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);
        Task<HttpResponseMessage>? removalSent = null;
        _beforeSave.Once(async () =>
        {
            removalSent = browser.SendAsync(HttpMethod.Delete, $"/api/flows/{flowId}", new { mirrors = "remove" });
            await Eventually.WaitUntilAsync("the removal waiting for the answer", () => _world.Application.Logs.Entries.Any(entry =>
                entry.Category == typeof(FlowRunClaim).FullName && entry.Message.Contains(flowId.ToString(), StringComparison.Ordinal) && entry.Message.Contains("waits", StringComparison.Ordinal)));
        });

        // Act
        using var answer = await HeldRemovalsApi.SendAsync(browser, flowId, "keep", shown);
        Assert.NotNull(removalSent);
        using var removal = await removalSent.WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, answer.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, removal.StatusCode);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal(FlowState.Deleting, flow.State);
        Assert.Equal(30, (await _world.LinksAsync(flowId)).Count(link => link.State == LinkState.Retired));
        Assert.Empty(await OpenItemsAsync());
        Assert.False(Progress.IsActive(flowId));
    }

    // The other order: the removal of the flow holds it while it is saved, and an answer arrives. The answer waits for
    // the removal, then finds a flow being deleted and changes nothing.
    [Theory]
    [InlineData("remove")]
    [InlineData("keep")]
    public async Task HeldRemovals_SentWhileTheRemovalOfTheFlowHoldsIt_WaitForItAndAnswerNothingHeld(string choice)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);
        var removalSaving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var letRemovalSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _beforeSave.Once(async () =>
        {
            removalSaving.SetResult();
            await letRemovalSave.Task;
        });

        // Act
        var removalSent = browser.SendAsync(HttpMethod.Delete, $"/api/flows/{flowId}", new { mirrors = "remove" });
        await removalSaving.Task.WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);
        var answerSent = HeldRemovalsApi.SendAsync(browser, flowId, choice, shown);
        await WaitingAsync(flowId);
        letRemovalSave.SetResult();
        using var removal = await removalSent.WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);
        using var answer = await answerSent.WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Accepted, removal.StatusCode);
        Assert.Equal((HttpStatusCode.Conflict, "nothingHeld"), (answer.StatusCode, await HeldRemovalsApi.ReasonAsync(answer)));
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Deleting, false), (flow.State, flow.GuardWaivedForNextRun));
        Assert.DoesNotContain(await _world.LinksAsync(flowId), link => link.State == LinkState.Retired);
        Assert.Empty(await OpenItemsAsync());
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

    // The owner disables the flow between the answer's read and its save, as from a second window; a disable does not
    // claim the flow. The answer loses its save, compares again with the same marks, and is applied to the links it
    // named; the flow stays disabled.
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

    // Only the instance that holds the lease answers: on another one the answer is refused before it claims the flow.
    [Fact]
    public async Task HeldRemovals_OnAnInstanceWithoutTheLease_AreRefusedWithoutClaimingTheFlow()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await HeldAsync();
        var shown = await HeldRemovalsApi.ShownAsync(browser, flowId);
        var before = await StoredAsync(flowId);
        using var other = _world.StartApplication(_world.Directory);

        // Act
        HeldRemovalsOutcome outcome;
        await using (var scope = other.Services.CreateAsyncScope())
        {
            outcome = await scope.ServiceProvider.GetRequiredService<ResolveHeldRemovals>().ExecuteAsync(flowId, HeldRemovalsChoice.Keep, shown, TestContext.Current.CancellationToken);
        }

        // Assert
        Assert.Equal(HeldRemovalsOutcome.InstanceNotActive, outcome);
        Assert.False(other.Services.GetRequiredService<RunProgress>().IsActive(flowId));
        Assert.Equal(before, await StoredAsync(flowId));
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

    // An answer waiting for a hold of its flow says so in the log; the tests wait for that line before they release it.
    private Task WaitingAsync(Guid flowId) =>
        Eventually.WaitUntilAsync("an answer waiting for its flow", () => _world.Application.Logs.Entries.Any(entry =>
            entry.Category == typeof(ResolveHeldRemovals).FullName && entry.Message.Contains(flowId.ToString(), StringComparison.Ordinal) && entry.Message.Contains("waits", StringComparison.Ordinal)));

    private Task<List<AttentionItem>> OpenItemsAsync() =>
        _world.ReadAsync(database => database.AttentionItems.AsNoTracking().Where(item => item.ResolvedAt == null).ToListAsync());

    // What an answer that changes nothing must leave as it was: the flow's row, its links' states and marks, its items.
    private async Task<string> StoredAsync(Guid flowId)
    {
        var flow = await _world.FlowAsync(flowId);
        var links = await _world.LinksAsync(flowId);
        var items = await _world.ReadAsync(database => database.AttentionItems.AsNoTracking()
            .Where(item => item.SubjectKind == AttentionSubjectKinds.Flow && item.SubjectId == flowId)
            .OrderBy(item => item.Id)
            .ToListAsync());
        return JsonSerializer.Serialize(new
        {
            flow.Version,
            State = flow.State.ToString(),
            PauseReason = flow.PauseReason?.ToString(),
            flow.GuardWaivedForNextRun,
            flow.NextDueAt,
            Links = links.Select(link => new { link.Id, State = link.State.ToString(), link.HeldForRemovalAt }),
            Items = items.Select(item => new { item.Id, item.Kind, item.Version, item.ResolvedAt, item.Details.Count }),
        });
    }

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

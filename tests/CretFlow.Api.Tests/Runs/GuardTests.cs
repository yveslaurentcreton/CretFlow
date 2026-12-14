using System.Net;
using System.Text.Json;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using CretFlow.Connectors.Flows;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Runs;

// The guard and the reconcile with the synthetic chain, where a test scripts what a confirmation read answers or throws,
// and the edges of the held removals' endpoints.
public sealed class GuardTests : IDisposable
{
    private readonly ConfirmationScript _confirmations = new();
    private readonly RunWorld _world;

    public GuardTests()
    {
        _world = new RunWorld(application => application.WithServices(services =>
        {
            services.AddSingleton(_confirmations);
            services.AddScoped<INodeType, ConfirmingTrigger>();
        }));
    }

    public void Dispose() => _world.Dispose();

    // An exception that ReadOneAsync throws for one link is that item's failure; the other 14 are confirmed.
    [Fact]
    public async Task Rebaseline_ReadOneThrowsForOneOf15Candidates_FailsThatItemWithTheStepAndTypeAndRemovesTheOther14()
    {
        // Arrange
        var flowId = await FlowAsync();
        var events = Enumerable.Range(0, 100).Select(index => SyntheticSource.Upsert($"event-{index:000}", $"Contoso review {index}", RunWorld.At(11, 0).AddHours(index))).ToArray();
        _world.Source.Snapshot(null, "cursor-1", SnapshotReason.NoCursor, events);
        Assert.Equal(RunOutcome.Succeeded, Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId)).Outcome);
        _world.Source.Snapshot("cursor-1", "cursor-2", SnapshotReason.Scheduled, events[15..]);
        _confirmations.Throwing = "event-007";
        var linkOf7 = (await _world.LinksAsync(flowId)).Single(link => link.SourceKey == "event-007").Id;

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId, RunReason.Rebaseline));

        // Assert
        Assert.Equal(RunOutcome.FailedItems, result.Outcome);
        Assert.Equal(Enumerable.Range(0, 15).Select(index => $"event-{index:000}"), _confirmations.Asked.Order(StringComparer.Ordinal));
        var removed = _world.Target.Requests.Skip(100).Where(request => request.Event is null).Select(request => request.SourceKey).ToList();
        Assert.Equal(Enumerable.Range(0, 15).Where(index => index != 7).Select(index => $"event-{index:000}"), removed.Order(StringComparer.Ordinal));
        var retry = Assert.Single(await _world.RetryItemsAsync(flowId));
        Assert.Equal(("event-007", RetryOperation.Read, "reconcile.InvalidOperationException"), (retry.SourceKey, retry.Operation, retry.LastErrorCode));
        var failed = Assert.Single(await _world.ItemsAsync(result.RunId), item => item.Action == RunItemAction.Failed);
        Assert.Equal(("source", "reconcile.InvalidOperationException", (Guid?)linkOf7), (failed.NodeId, failed.ErrorCode, failed.LinkId));
        Assert.Equal("cursor-2", (await _world.FlowAsync(flowId)).CursorJson);
        Assert.DoesNotContain(_world.Application.Logs.Entries, entry => entry.Message.Contains(ConfirmingTrigger.Secret, StringComparison.Ordinal));
    }

    // REQ-028: events the shape now filters out count as removals, whatever their origin; an ordinary run of 25 such
    // events among 30 mirrors is held.
    [Fact]
    public async Task Execute_OrdinaryBatchWhoseShapeFiltersOut25Mirrors_IsHeld()
    {
        // Arrange
        var flowId = await FlowAsync();
        var events = Enumerable.Range(0, 30).Select(index => SyntheticSource.Event($"event-{index:000}", $"Contoso review {index}", RunWorld.At(11, 0).AddHours(index))).ToArray();
        _world.Source.Snapshot(null, "cursor-1", SnapshotReason.NoCursor, [.. events.Select(SyntheticSource.Upsert)]);
        await _world.RunAsync(flowId);
        _world.Source.Batch("cursor-1", "cursor-2", [.. events.Take(25).Select(calendarEvent => SyntheticSource.Upsert(calendarEvent with { IsCancelled = true }))]);
        var requests = _world.Target.Requests.Count;

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.Held, result.Outcome);
        Assert.Equal(requests, _world.Target.Requests.Count);
        Assert.Equal(25, (await _world.LinksAsync(flowId)).Count(link => link.HeldForRemovalAt is not null));
        Assert.Equal("cursor-1", (await _world.FlowAsync(flowId)).CursorJson);
    }

    // The owner disabled and enabled a held flow instead of deciding, and the events came back: the run that moves the
    // cursor releases every hold and resolves the item, since the condition cleared.
    [Fact]
    public async Task Execute_RunAfterAHoldMovesTheCursor_ReleasesEveryHoldAndResolvesTheItem()
    {
        // Arrange
        var flowId = await FlowAsync();
        var events = Enumerable.Range(0, 30).Select(index => SyntheticSource.Upsert($"event-{index:000}", $"Contoso review {index}", RunWorld.At(11, 0).AddHours(index))).ToArray();
        _world.Source.Snapshot(null, "cursor-1", SnapshotReason.NoCursor, events);
        await _world.RunAsync(flowId);
        _world.Source.Snapshot("cursor-1", "cursor-2", SnapshotReason.Scheduled);
        Assert.Equal(RunOutcome.Held, Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId)).Outcome);
        Assert.Equal(30, (await _world.LinksAsync(flowId)).Count(link => link.HeldForRemovalAt is not null));
        await _world.ChangeFlowAsync(flowId, flow => flow.Disable());
        await _world.ChangeFlowAsync(flowId, flow => flow.Enable(_world.Clock.GetUtcNow().UtcDateTime));
        _world.Source.Snapshot("cursor-1", "cursor-2", SnapshotReason.Scheduled, events);

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.Succeeded, result.Outcome);
        Assert.DoesNotContain(await _world.LinksAsync(flowId), link => link.HeldForRemovalAt is not null);
        var item = Assert.Single(await _world.ReadAsync(database => Task.FromResult(database.AttentionItems.ToList())));
        Assert.NotNull(item.ResolvedAt);
    }

    // The guard's threshold is the larger of the minimum and the percentage, rounded up.
    [Theory]
    [InlineData(20, 25, 100, 25)]
    [InlineData(20, 25, 40, 20)]
    [InlineData(20, 25, 101, 26)]
    [InlineData(1, 100, 0, 1)]
    public void Threshold_MinimumPercentAndLinksInside_IsTheLargerRoundedUp(int minimum, int percent, int inside, int expected) =>
        Assert.Equal(expected, GuardStep.Threshold(new FlowSettings(minimum, percent), inside));

    // A flow that is not paused for held removals has nothing to decide.
    [Theory]
    [InlineData("remove")]
    [InlineData("keep")]
    public async Task HeldRemovals_FlowNotPausedForThem_Answers409NothingHeldAndChangesNothing(string choice)
    {
        // Arrange
        var flowId = await FlowAsync();
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var before = await _world.FlowAsync(flowId);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/flows/{flowId}/held-removals/{choice}");
        using var unknown = await browser.SendAsync(HttpMethod.Post, $"/api/flows/{Guid.NewGuid()}/held-removals/{choice}");

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("nothingHeld", problem.RootElement.GetProperty("reason").GetString());
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        var after = await _world.FlowAsync(flowId);
        Assert.Equal((before.Version, false, before.NextDueAt), (after.Version, after.GuardWaivedForNextRun, after.NextDueAt));
    }

    // The flows form takes the guard's range from the node types' answer, as every other range.
    [Fact]
    public async Task NodeTypes_Always_DeclareTheGuardsRangeAndDefaultsAsTheFlowsSettings()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Get, "/api/node-types");

        // Assert
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var flowSettings = document.RootElement.GetProperty("flowSettings");
        var guard = flowSettings.GetProperty("settingsSchema").GetProperty("properties").GetProperty("guard").GetProperty("properties");
        Assert.Equal((1, 10_000), (guard.GetProperty("minimum").GetProperty("minimum").GetInt32(), guard.GetProperty("minimum").GetProperty("maximum").GetInt32()));
        Assert.Equal((1, 100), (guard.GetProperty("percent").GetProperty("minimum").GetInt32(), guard.GetProperty("percent").GetProperty("maximum").GetInt32()));
        Assert.Equal(20, flowSettings.GetProperty("defaultSettings").GetProperty("guard").GetProperty("minimum").GetInt32());
    }

    // The owner disables the flow while a run is held: the run is recorded as held, and the flow stays disabled with
    // nothing waiting for a decision.
    [Fact]
    public async Task Execute_HeldRunOfAFlowDisabledMeanwhile_RecordsTheRunAsHeldWithoutPausingOrRaisingAnItem()
    {
        // Arrange
        var flowId = await FlowAsync();
        var events = Enumerable.Range(0, 30).Select(index => SyntheticSource.Upsert($"event-{index:000}", $"Contoso review {index}", RunWorld.At(11, 0).AddHours(index))).ToArray();
        _world.Source.Snapshot(null, "cursor-1", SnapshotReason.NoCursor, events);
        await _world.RunAsync(flowId);
        _world.Source.Snapshot("cursor-1", "cursor-2", SnapshotReason.Scheduled);
        _world.Source.DuringRead = _ => _world.ChangeFlowAsync(flowId, flow => flow.Disable());

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.Held, result.Outcome);
        Assert.Empty(_confirmations.Asked);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Disabled, "cursor-1"), (flow.State, flow.CursorJson));
        Assert.DoesNotContain(await _world.LinksAsync(flowId), link => link.HeldForRemovalAt is not null);
        Assert.Equal(0, await _world.ReadAsync(database => Task.FromResult(database.AttentionItems.Count())));
    }

    // "Remove them" approves the removals the owner saw, not whatever the next run brings: a waived run whose batch lacks
    // 30 more links than the held ones (the waived run failed first, or the source changed meanwhile) is held again, and
    // the owner decides on all of them.
    [Fact]
    public async Task RemoveThem_WaivedRunWithMoreNewRemovalsThanTheThreshold_IsHeldAgainAndRemovesNothing()
    {
        // Arrange
        var flowId = await FlowAsync();
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var events = Hundred();
        _world.Source.Snapshot(null, "cursor-1", SnapshotReason.NoCursor, events);
        await _world.RunAsync(flowId);
        _world.Source.Snapshot("cursor-1", "cursor-2", SnapshotReason.Scheduled, events[30..]);
        Assert.Equal(RunOutcome.Held, Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId)).Outcome);
        Assert.Equal(HttpStatusCode.NoContent, await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/held-removals/remove"));
        _world.Source.Snapshot("cursor-1", "cursor-2", SnapshotReason.Scheduled, events[60..]);
        var requests = _world.Target.Requests.Count;

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.Held, result.Outcome);
        Assert.Equal(requests, _world.Target.Requests.Count);
        Assert.Empty(_confirmations.Asked);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Paused, (PauseReason?)PauseReason.RemovalsHeld, "cursor-1", false), (flow.State, flow.PauseReason, flow.CursorJson, flow.GuardWaivedForNextRun));
        Assert.Equal(60, (await _world.LinksAsync(flowId)).Count(link => link.HeldForRemovalAt is not null));
        var item = Assert.Single(await _world.ReadAsync(database => Task.FromResult(database.AttentionItems.Where(item => item.ResolvedAt == null).ToList())));
        Assert.Equal((60, 25), (item.Details.Count, item.Details.Threshold));
    }

    // The waiver still lets the held removals through when the batch adds fewer new ones than the threshold.
    [Fact]
    public async Task RemoveThem_WaivedRunWithAFewNewRemovalsBesideTheHeldOnes_RemovesAllOfThem()
    {
        // Arrange
        var flowId = await FlowAsync();
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var events = Hundred();
        _world.Source.Snapshot(null, "cursor-1", SnapshotReason.NoCursor, events);
        await _world.RunAsync(flowId);
        _world.Source.Snapshot("cursor-1", "cursor-2", SnapshotReason.Scheduled, events[30..]);
        await _world.RunAsync(flowId);
        Assert.Equal(HttpStatusCode.NoContent, await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/held-removals/remove"));
        _world.Source.Snapshot("cursor-1", "cursor-2", SnapshotReason.Scheduled, events[40..]);

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.Succeeded, result.Outcome);
        Assert.Equal(40, _confirmations.Asked.Count);
        Assert.Equal(60, (await _world.LinksAsync(flowId)).Count);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal((FlowState.Active, "cursor-2", false), (flow.State, flow.CursorJson, flow.GuardWaivedForNextRun));
    }

    // REQ-027 at the window's borders (the end is exclusive): a link that ends exactly at the start is retired without a
    // read, one that ends a minute later is confirmed; one that starts exactly at the end is left alone, one a minute
    // earlier is confirmed. A candidate whose read finds it cancelled is removed.
    [Fact]
    public async Task Rebaseline_LinksAtTheWindowsBorders_RetiresConfirmsOrLeavesEachByWhereItLies()
    {
        // Arrange
        var flowId = await FlowAsync();
        var start = SyntheticSource.Window.StartUtc;
        var end = SyntheticSource.Window.EndUtc;
        var endsAtStart = SyntheticSource.Event("ends-at-start", "Contoso review", start.AddHours(-1), TimeSpan.FromHours(1));
        var endsAfterStart = SyntheticSource.Event("ends-after-start", "Contoso review", start.AddHours(-1), TimeSpan.FromMinutes(61));
        var startsBeforeEnd = SyntheticSource.Event("starts-before-end", "Fabrikam review", end.AddMinutes(-1), TimeSpan.FromHours(1));
        var startsAtEnd = SyntheticSource.Event("starts-at-end", "Fabrikam review", end, TimeSpan.FromHours(1));
        _world.Source.Snapshot(null, "cursor-1", SnapshotReason.NoCursor, [.. new[] { endsAtStart, endsAfterStart, startsBeforeEnd, startsAtEnd }.Select(SyntheticSource.Upsert)]);
        await _world.RunAsync(flowId);
        _world.Source.Snapshot("cursor-1", "cursor-2", SnapshotReason.Scheduled);
        _confirmations.Answer = key => key == startsBeforeEnd.SourceKey ? SyntheticSource.Upsert(startsBeforeEnd with { IsCancelled = true }) : null;

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(RunOutcome.Succeeded, result.Outcome);
        Assert.Equal(["ends-after-start", "starts-before-end"], _confirmations.Asked.Order(StringComparer.Ordinal));
        var links = await _world.LinksAsync(flowId);
        Assert.Equal(
            [("ends-at-start", LinkState.Retired), ("starts-at-end", LinkState.Active)],
            links.Select(link => (link.SourceKey, link.State)).OrderBy(link => link.SourceKey, StringComparer.Ordinal));
        var items = await _world.ItemsAsync(result.RunId);
        Assert.Equal(1, items.Count(item => item.Action == RunItemAction.Retired));
        Assert.Equal(2, items.Count(item => item.Action == RunItemAction.Removed));
    }

    // REQ-028: the threshold is 25 percent of the active links inside the window (here 100 of 140; 40 lie beyond its
    // end), and only a count above it holds: 25 missing pass, 26 are held.
    [Theory]
    [InlineData(25, false)]
    [InlineData(26, true)]
    public async Task Rebaseline_MissingLinksAtAndAboveTheThresholdOfTheLinksInsideTheWindow_PassOrAreHeld(int missing, bool held)
    {
        // Arrange
        var flowId = await FlowAsync();
        var events = Hundred();
        var beyond = Enumerable.Range(0, 40).Select(index => SyntheticSource.Upsert($"beyond-{index:000}", $"Fabrikam review {index}", SyntheticSource.Window.EndUtc.AddHours(index))).ToArray();
        _world.Source.Snapshot(null, "cursor-1", SnapshotReason.NoCursor, [.. events, .. beyond]);
        await _world.RunAsync(flowId);
        _world.Source.Snapshot("cursor-1", "cursor-2", SnapshotReason.Scheduled, events[missing..]);

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(held ? RunOutcome.Held : RunOutcome.Succeeded, result.Outcome);
        Assert.Equal(held ? 0 : missing, _confirmations.Asked.Count);
    }

    // The list shows a held event's title only while the title retention keeps it (REQ-059); the item stores none.
    [Fact]
    public async Task AttentionList_HeldRemovalsPastTheTitleRetention_ShowTheirStartsWithoutTitles()
    {
        // Arrange
        var flowId = await FlowAsync();
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var events = Hundred()[..30];
        _world.Source.Snapshot(null, "cursor-1", SnapshotReason.NoCursor, events);
        await _world.RunAsync(flowId);
        _world.Source.Snapshot("cursor-1", "cursor-2", SnapshotReason.Scheduled);
        Assert.Equal(RunOutcome.Held, Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId)).Outcome);
        var within = await HeldTitlesAsync(browser);

        // Act
        _world.Clock.Advance(TimeSpan.FromDays(31));
        await _world.Application.Services.GetRequiredService<InstanceLeaseHolder>().TakeOrRenewAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, await browser.SignInAsync());
        var past = await HeldTitlesAsync(browser);

        // Assert
        Assert.Equal(30, within.Count);
        Assert.All(within, title => Assert.StartsWith("Contoso review", title, StringComparison.Ordinal));
        Assert.Equal(30, past.Count);
        Assert.All(past, Assert.Null);
        var item = Assert.Single(await _world.ReadAsync(database => Task.FromResult(database.AttentionItems.ToList())));
        Assert.DoesNotContain("Contoso", JsonSerializer.Serialize(item.Details), StringComparison.Ordinal);
    }

    private static async Task<List<string?>> HeldTitlesAsync(Browser browser)
    {
        using var response = await browser.SendAsync(HttpMethod.Get, "/api/attention?state=open");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var item = Assert.Single(document.RootElement.GetProperty("items").EnumerateArray());
        return [.. item.GetProperty("heldRemovals").EnumerateArray().SelectMany(group => group.GetProperty("events").EnumerateArray()).Select(held => held.GetProperty("title").GetString())];
    }

    // With the retry set (S-026): removals that come from retries count toward the guard, and a held run keeps its retry
    // items owed, unchanged, until the owner decides; "Remove them" then removes the mirrors and empties the retry set.
    [Fact]
    public async Task Retries_ThirtyRetriedItemsReadAsRemovals_AreHeldWithTheirRetryItemsOwedUntilTheOwnerDecides()
    {
        // Arrange
        var flowId = await FlowAsync();
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var events = Hundred()[..30];
        _world.Source.Snapshot(null, "cursor-1", SnapshotReason.NoCursor, events);
        await _world.RunAsync(flowId);
        _world.Source.Batch("cursor-1", "cursor-2", [.. events.Select(upsert => new SourceUnreadable(upsert.SourceKey, "synthetic.unavailable"))]);
        Assert.Equal(RunOutcome.FailedItems, Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId)).Outcome);
        var owed = await _world.RetryItemsAsync(flowId);
        Assert.Equal(30, owed.Count);
        _world.Clock.Advance(TimeSpan.FromMinutes(5));
        await _world.Application.Services.GetRequiredService<InstanceLeaseHolder>().TakeOrRenewAsync(TestContext.Current.CancellationToken);
        var requests = _world.Target.Requests.Count;

        // Act
        var held = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert: held, nothing applied, the retry items as they were.
        Assert.Equal(RunOutcome.Held, held.Outcome);
        Assert.Equal(requests, _world.Target.Requests.Count);
        Assert.Equal(30, (await _world.LinksAsync(flowId)).Count(link => link.HeldForRemovalAt is not null));
        var stillOwed = await _world.RetryItemsAsync(flowId);
        Assert.Equal(
            owed.Select(retry => (retry.SourceKey, retry.Attempts, retry.NextAttemptAt)).OrderBy(retry => retry.SourceKey, StringComparer.Ordinal),
            stillOwed.Select(retry => (retry.SourceKey, retry.Attempts, retry.NextAttemptAt)).OrderBy(retry => retry.SourceKey, StringComparer.Ordinal));

        // "Remove them": the next run reads the retries again and removes the 30 mirrors.
        Assert.Equal(HttpStatusCode.NoContent, await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/held-removals/remove"));
        Assert.Equal(RunOutcome.Succeeded, Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId)).Outcome);
        Assert.Empty(await _world.LinksAsync(flowId));
        Assert.Empty(await _world.RetryItemsAsync(flowId));
    }

    private static SourceUpsert[] Hundred() =>
        [.. Enumerable.Range(0, 100).Select(index => SyntheticSource.Upsert($"event-{index:000}", $"Contoso review {index}", RunWorld.At(11, 0).AddHours(index)))];

    private async Task<Guid> FlowAsync()
    {
        var definition = RunWorld.Definition();
        definition["nodes"]![0]!["type"] = ConfirmingTrigger.TypeKey;
        var flowId = await FlowSeed.FlowAsync(_world.Application, definition);
        await _world.ChangeFlowAsync(flowId, flow => flow.Enable(_world.Clock.GetUtcNow().UtcDateTime));
        return flowId;
    }

    // What the confirmation reads answer: a removal, except for the key that throws.
    private sealed class ConfirmationScript
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _asked = new();

        public string? Throwing { get; set; }

        // Null answers a removal.
        public Func<string, SourceItem?> Answer { get; set; } = _ => null;

        public IReadOnlyList<string> Asked => [.. _asked];

        public SourceItem ReadOne(string sourceKey)
        {
            _asked.Enqueue(sourceKey);
            return sourceKey == Throwing
                ? throw new InvalidOperationException($"Cannot read {ConfirmingTrigger.Secret}.")
                : Answer(sourceKey) ?? new SourceRemoval(sourceKey);
        }
    }

    // The scripted trigger's batches, with confirmation reads the test scripts.
    private sealed class ConfirmingTrigger(SyntheticSource source, ConfirmationScript confirmations) : ITriggerNode
    {
        public const string TypeKey = "synthetic.confirmingTrigger";

        // Content an exception's message may carry, which must reach no log.
        public const string Secret = "Fabrikam board meeting";

        public string Key => TypeKey;

        public NodeKind Kind => NodeKind.Trigger;

        public string? ConnectionProvider => null;

        public JsonElement SettingsSchema => SyntheticSettings.Schema;

        public JsonElement DefaultSettings => SyntheticSettings.Empty;

        public IReadOnlyList<NodeSettingsProblem> Validate(JsonElement settings) => [];

        public Task<TriggerResult> ReadAsync(TriggerRequest request, INodeRunContext context, CancellationToken cancellationToken) => source.ReadAsync(request);

        public Task<SourceItem> ReadOneAsync(Guid connectionId, string sourceKey, INodeRunContext context, CancellationToken cancellationToken) =>
            Task.FromResult(confirmations.ReadOne(sourceKey));
    }
}

using System.Net;
using System.Text.Json;
using CretFlow.Api.Attention;
using CretFlow.Api.Data;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Runs;

// S-055: a run and an answer to the flow's attention item at the same moment (REQ-042, REQ-048). The two writers are
// arranged, not raced: the test acts at a read of the flow's open item, so that the second save meets the row the first
// save changed. Afterwards no abandoned item is without an open item, and neither the answer nor the run's record is
// lost.
public sealed class AttentionAnswerRaceTests : IDisposable
{
    private const string Abandoned = "event-a";
    private const string AtItsLastAttempt = "event-b";

    private static readonly DateTime StartOfAbandoned = RunWorld.At(14, 10);
    private static readonly DateTime StartAtItsLastAttempt = RunWorld.At(15, 9);

    private readonly Moments _moments = new();
    private readonly BeforeSave _beforeSave = new();
    private readonly RunWorld _world;

    public AttentionAnswerRaceTests()
    {
        _world = new RunWorld(application => application.WithServices(services =>
        {
            services.AddScoped<IAttentionItemRepository>(provider => new ObservedItems(_moments, new AttentionItemRepository(provider.GetRequiredService<CretFlowDbContext>())));
            services.AddScoped<IUnitOfWork>(provider => new ObservedUnitOfWork(_beforeSave, provider.GetRequiredService<CretFlowDbContext>()));
        }));
    }

    public void Dispose() => _world.Dispose();

    // The acceptance criterion: "Retry" resolves the flow's item while a run abandons another item. The answer lands
    // before or after the run read the open item, and in either case before the run saves the abandonment. The
    // abandoned item the owner saw is tried again, and the newly abandoned one is listed in an open item.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_AbandonsAnItemWhileRetryResolvesTheFlowsItem_LeavesAnOpenItemThatListsTheNewlyAbandonedItem(bool afterTheRunReadTheItem)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await OneAbandonedAndOneAtItsLastAttemptAsync();
        HttpStatusCode? retried = null;
        _moments.At(afterTheRunReadTheItem, async () => retried = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/retry-items/retry"));

        // Act
        var result = await _world.RunAsync(flowId);

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, retried);
        Assert.Equal(RunOutcome.FailedItems, Assert.IsType<RunExecution.Finished>(result).Outcome);
        var retryItems = (await _world.RetryItemsAsync(flowId)).ToDictionary(item => item.SourceKey, StringComparer.Ordinal);
        Assert.Equal((0, false), (retryItems[Abandoned].Attempts, retryItems[Abandoned].Abandoned));
        Assert.Equal((RetryItem.MaximumAttempts, true), (retryItems[AtItsLastAttempt].Attempts, retryItems[AtItsLastAttempt].Abandoned));
        var open = Assert.Single(await ItemsAsync(browser, "open"));
        Assert.Equal(AttentionKinds.FlowItemFailed, open.GetProperty("kind").GetString());
        Assert.Equal(1, open.GetProperty("details").GetProperty("count").GetInt32());
        var listed = Assert.Single(open.GetProperty("failedItems").EnumerateArray());
        Assert.Equal(("google.503", StartAtItsLastAttempt), (listed.GetProperty("errorCode").GetString(), listed.GetProperty("eventStartUtc").GetDateTime().ToUniversalTime()));
        Assert.Single(await ItemsAsync(browser, "resolved"));
    }

    // The other order: the run's abandonment is saved while "Retry" is under way, right before or right after it read
    // the flow's item, and the run ends only afterwards. The answer covers what is stored when it is saved, so the newly
    // abandoned item is tried again with the one the owner saw, and nothing stays abandoned behind a resolved item.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retry_ARunAbandonsAnotherItemWhileItIsUnderWay_TriesThatItemAgainToo(bool afterRetryReadTheItem)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await OneAbandonedAndOneAtItsLastAttemptAsync();
        var abandonmentSaved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _world.AtHook = async (hook, _) =>
        {
            if (hook is RunHook.AfterLinkSaved)
            {
                abandonmentSaved.TrySetResult();
                await answered.Task;
            }
        };
        Task<RunExecution>? run = null;
        _moments.At(afterRetryReadTheItem, async () =>
        {
            run = _world.RunAsync(flowId);
            await abandonmentSaved.Task.WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        });

        // Act
        var retriedAt = _world.Clock.GetUtcNow().UtcDateTime;
        var retried = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/retry-items/retry");
        answered.SetResult();
        var result = await run!;

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, retried);
        Assert.Equal(RunOutcome.FailedItems, Assert.IsType<RunExecution.Finished>(result).Outcome);
        var retryItems = await _world.RetryItemsAsync(flowId);
        Assert.Equal(
            [(Abandoned, 0, false, retriedAt), (AtItsLastAttempt, 0, false, retriedAt)],
            retryItems.Select(item => (item.SourceKey, item.Attempts, item.Abandoned, item.NextAttemptAt)).OrderBy(item => item.SourceKey, StringComparer.Ordinal));
        Assert.Empty(await ItemsAsync(browser, "open"));
        Assert.Single(await ItemsAsync(browser, "resolved"));
    }

    // The last moment of that order: "Retry" has resolved the flow's item and listed the abandoned items, and the run
    // saves the abandonment of another item right before "Retry" saves. The abandonment changes what the item says, so
    // "Retry" loses its save on the item's version and is made again on what is stored then: the newly abandoned item is
    // tried again too.
    [Fact]
    public async Task Retry_ARunAbandonsAnotherItemAfterItListedTheAbandonedItems_LosesItsSaveAndTriesThatItemAgainToo()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await OneAbandonedAndOneAtItsLastAttemptAsync();
        var abandonmentSaved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _world.AtHook = async (hook, _) =>
        {
            if (hook is RunHook.AfterLinkSaved)
            {
                abandonmentSaved.TrySetResult();
                await answered.Task;
            }
        };
        Task<RunExecution>? run = null;
        _beforeSave.Once(async () =>
        {
            run = _world.RunAsync(flowId);
            await abandonmentSaved.Task.WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        });

        // Act
        var retriedAt = _world.Clock.GetUtcNow().UtcDateTime;
        var retried = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/retry-items/retry");
        answered.SetResult();
        var result = await run!;

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, retried);
        Assert.Equal(RunOutcome.FailedItems, Assert.IsType<RunExecution.Finished>(result).Outcome);
        var retryItems = await _world.RetryItemsAsync(flowId);
        Assert.Equal(
            [(Abandoned, 0, false, retriedAt), (AtItsLastAttempt, 0, false, retriedAt)],
            retryItems.Select(item => (item.SourceKey, item.Attempts, item.Abandoned, item.NextAttemptAt)).OrderBy(item => item.SourceKey, StringComparer.Ordinal));
        Assert.Empty(await ItemsAsync(browser, "open"));
        Assert.Single(await ItemsAsync(browser, "resolved"));
    }

    // "Retry" for a flow without an open item, as from a second window whose list is not up to date, while a run
    // abandons an item and opens the flow's item for it: the answer resets that item, so it also resolves the item the
    // run opened for it. No open item is left that lists nothing.
    [Fact]
    public async Task Retry_NoItemIsOpenAndARunAbandonsAnItemWhileItIsUnderWay_ResolvesTheItemTheRunOpenedForIt()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(AtItsLastAttempt, "Fabrikam review", StartAtItsLastAttempt));
        _world.Source.ReadOne = key => SyntheticSource.Upsert(key, "Fabrikam review", StartAtItsLastAttempt);
        _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Failed("google.503"));
        for (var attempt = 1; attempt < RetryItem.MaximumAttempts; attempt++)
        {
            await _world.RunAsync(flowId);
            _world.Clock.Advance(TimeSpan.FromHours(1));
        }

        Assert.Empty(await ItemsAsync(browser, "open"));
        var abandonmentSaved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _world.AtHook = async (hook, _) =>
        {
            if (hook is RunHook.AfterLinkSaved)
            {
                abandonmentSaved.TrySetResult();
                await answered.Task;
            }
        };
        Task<RunExecution>? run = null;
        _moments.At(afterTheRead: true, async () =>
        {
            run = _world.RunAsync(flowId);
            await abandonmentSaved.Task.WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        });

        // Act
        var retried = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/retry-items/retry");
        answered.SetResult();
        await run!;

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, retried);
        var retry = Assert.Single(await _world.RetryItemsAsync(flowId));
        Assert.Equal((0, false), (retry.Attempts, retry.Abandoned));
        Assert.Empty(await ItemsAsync(browser, "open"));
        Assert.Equal(AttentionKinds.FlowItemFailed, Assert.Single(await ItemsAsync(browser, "resolved")).GetProperty("kind").GetString());
    }

    // An abandoned item that a later batch brings again fails once more, while "Retry" resets it and resolves the flow's
    // item between the run's read and its save. The run's record is made again on the item as "Retry" left it: the
    // failure is the first of the new round, due again after the first wait, and the item is neither abandoned nor
    // listed. Before, the run wrote its ninth attempt over the reset.
    [Fact]
    public async Task Run_AnAbandonedItemFailsAgainWhileRetryResetsIt_CountsTheFailureAsTheFirstOfTheNewRound()
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(Abandoned, "Contoso planning", StartOfAbandoned));
        _world.Source.ReadOne = key => SyntheticSource.Upsert(key, "Contoso planning", StartOfAbandoned);
        _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Failed("google.503"));
        for (var attempt = 1; attempt <= RetryItem.MaximumAttempts; attempt++)
        {
            await _world.RunAsync(flowId);
            _world.Clock.Advance(TimeSpan.FromHours(1));
        }

        Assert.True(Assert.Single(await _world.RetryItemsAsync(flowId)).Abandoned);
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert(Abandoned, "Contoso planning, moved", StartOfAbandoned.AddHours(1)));
        HttpStatusCode? retried = null;
        _moments.At(afterTheRead: true, async () => retried = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/retry-items/retry"));
        var now = _world.Clock.GetUtcNow().UtcDateTime;

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, retried);
        Assert.Equal(RunOutcome.FailedItems, result.Outcome);
        var retry = Assert.Single(await _world.RetryItemsAsync(flowId));
        Assert.Equal((1, false, now + RetryItem.FirstBackoff, "google.503"), (retry.Attempts, retry.Abandoned, retry.NextAttemptAt, retry.LastErrorCode));
        Assert.Empty(await ItemsAsync(browser, "open"));
        Assert.Single(await ItemsAsync(browser, "resolved"));
        Assert.Equal(RunItemAction.Failed, Assert.Single(await _world.ItemsAsync(result.RunId)).Action);
    }

    // An abandoned item that a later batch brings again leaves the retry set in the save of its own record, which also
    // resolves the flow's item. "Retry" resolves that item between the run's read and its save: the run's save is made
    // once more, and what the run did for the item (its link and its entry in the activity) is stored once, as if the
    // answer had come a moment earlier. The write to the target is not repeated.
    [Theory]
    [InlineData(Leaves.Created)]
    [InlineData(Leaves.Updated)]
    [InlineData(Leaves.Removed)]
    [InlineData(Leaves.Skipped)]
    [InlineData(Leaves.Unchanged)]
    public async Task Run_AnAbandonedItemLeavesTheRetrySetWhileRetryResolvesTheFlowsItem_StoresItsRecordOnce(Leaves how)
    {
        // Arrange
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var flowId = await _world.ActiveFlowAsync();
        var original = SyntheticSource.Upsert(Abandoned, "Contoso planning", StartOfAbandoned);
        var moved = SyntheticSource.Upsert(Abandoned, "Contoso planning, moved", StartOfAbandoned.AddHours(1));
        string? cursor = null;
        var batches = 0;
        void Batch(SourceItem item)
        {
            var next = $"cursor-{++batches}";
            _world.Source.Batch(cursor, next, item);
            cursor = next;
        }

        var mirrored = how is Leaves.Updated or Leaves.Removed or Leaves.Unchanged;
        if (mirrored)
        {
            Batch(original);
            Assert.Equal(RunOutcome.Succeeded, Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId)).Outcome);
        }

        SourceItem failing = how switch
        {
            Leaves.Created or Leaves.Skipped => original,
            Leaves.Removed => new SourceRemoval(Abandoned),
            _ => moved,
        };
        Batch(failing);
        _world.Source.ReadOne = _ => failing;
        _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Failed("google.503"));
        for (var attempt = 1; attempt <= RetryItem.MaximumAttempts; attempt++)
        {
            await _world.RunAsync(flowId);
            _world.Clock.Advance(TimeSpan.FromHours(1));
        }

        Assert.True(Assert.Single(await _world.RetryItemsAsync(flowId)).Abandoned);
        Assert.Single(await ItemsAsync(browser, "open"));
        _world.Target.Script = null;
        Batch(how switch
        {
            Leaves.Created => moved,
            Leaves.Updated => SyntheticSource.Upsert(Abandoned, "Contoso planning, moved again", StartOfAbandoned.AddHours(2)),
            Leaves.Removed => new SourceRemoval(Abandoned),
            Leaves.Skipped => SyntheticSource.Upsert(original.Event with { IsCancelled = true }),
            _ => original,
        });
        var requestsBefore = _world.Target.Requests.Count;
        HttpStatusCode? retried = null;
        _moments.At(afterTheRead: true, async () => retried = await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/retry-items/retry"));

        // Act
        var result = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, retried);
        Assert.Equal(RunOutcome.Succeeded, result.Outcome);
        Assert.Empty(await _world.RetryItemsAsync(flowId));
        Assert.Empty(await ItemsAsync(browser, "open"));
        Assert.Single(await ItemsAsync(browser, "resolved"));
        Assert.Equal(how is Leaves.Skipped or Leaves.Unchanged ? 0 : 1, _world.Target.Requests.Count - requestsBefore);
        var links = await _world.LinksAsync(flowId);
        var items = await _world.ItemsAsync(result.RunId);
        var counts = (await _world.RunsAsync(flowId)).Single(run => run.Id == result.RunId).Counts;
        switch (how)
        {
            case Leaves.Created:
                Assert.Equal((RunItemAction.Created, (Guid?)Assert.Single(links).Id, 0), (Assert.Single(items).Action, items[0].LinkId, items[0].Position));
                Assert.Equal((StartOfAbandoned.AddHours(1), LinkState.Active, 1), (links[0].StartUtc, links[0].State, counts.Created));
                break;
            case Leaves.Updated:
                Assert.Equal((RunItemAction.Updated, (Guid?)Assert.Single(links).Id), (Assert.Single(items).Action, items[0].LinkId));
                Assert.Equal((StartOfAbandoned.AddHours(2), 1), (links[0].StartUtc, counts.Updated));
                break;
            case Leaves.Removed:
                Assert.Empty(links);
                Assert.Empty(_world.Target.Events);
                Assert.Equal((RunItemAction.Removed, 1), (Assert.Single(items).Action, counts.Removed));
                break;
            case Leaves.Skipped:
                Assert.Empty(links);
                Assert.Equal((RunItemAction.Skipped, 1), (Assert.Single(items).Action, counts.Skipped));
                break;
            default:
                Assert.Equal(StartOfAbandoned, Assert.Single(links).StartUtc);
                Assert.Empty(items);
                break;
        }
    }

    // Two failing events: after eight runs "event-a" is abandoned and listed in the flow's open item, and "event-b",
    // which the source brought one run later, has failed seven times and is due again.
    private async Task<Guid> OneAbandonedAndOneAtItsLastAttemptAsync()
    {
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(Abandoned, "Contoso planning", StartOfAbandoned));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert(AtItsLastAttempt, "Fabrikam review", StartAtItsLastAttempt));
        _world.Source.ReadOne = key => key == Abandoned
            ? SyntheticSource.Upsert(key, "Contoso planning", StartOfAbandoned)
            : SyntheticSource.Upsert(key, "Fabrikam review", StartAtItsLastAttempt);
        _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Failed("google.503"));
        for (var run = 1; run <= RetryItem.MaximumAttempts; run++)
        {
            await _world.RunAsync(flowId);
            _world.Clock.Advance(TimeSpan.FromHours(1));
        }

        var retryItems = (await _world.RetryItemsAsync(flowId)).ToDictionary(item => item.SourceKey, StringComparer.Ordinal);
        Assert.Equal((RetryItem.MaximumAttempts, true), (retryItems[Abandoned].Attempts, retryItems[Abandoned].Abandoned));
        Assert.Equal((RetryItem.MaximumAttempts - 1, false), (retryItems[AtItsLastAttempt].Attempts, retryItems[AtItsLastAttempt].Abandoned));
        var open = Assert.Single(await _world.ReadAsync(database => database.AttentionItems.AsNoTracking().Where(item => item.ResolvedAt == null).ToListAsync()));
        Assert.Equal((AttentionKinds.FlowItemFailed, 1), (open.Kind, open.Details.Count));
        return flowId;
    }

    private static async Task<List<JsonElement>> ItemsAsync(Browser browser, string state) =>
        [.. (await FlowManagementSeed.GetAsync(browser, $"/api/attention?state={state}")).GetProperty("items").EnumerateArray()];

    // How an abandoned item leaves the retry set: its mirror is created, updated or removed, the item is filtered out
    // without a mirror, or its mirror already holds what the source says.
    public enum Leaves
    {
        Created,
        Updated,
        Removed,
        Skipped,
        Unchanged,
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

    // What a test does at the next read of a flow's open flow.itemFailed item, once: before the read, or after it.
    private sealed class Moments
    {
        private Func<Task>? _before;
        private Func<Task>? _after;

        public void At(bool afterTheRead, Func<Task> act)
        {
            _before = afterTheRead ? null : act;
            _after = afterTheRead ? act : null;
        }

        public Task BeforeAsync() => Interlocked.Exchange(ref _before, null) is { } act ? act() : Task.CompletedTask;

        public Task AfterAsync() => Interlocked.Exchange(ref _after, null) is { } act ? act() : Task.CompletedTask;
    }

    private sealed class ObservedItems(Moments moments, IAttentionItemRepository items) : IAttentionItemRepository
    {
        public async Task<AttentionItem?> FindOpenAsync(string kind, AttentionSubject subject, CancellationToken cancellationToken)
        {
            if (kind != AttentionKinds.FlowItemFailed)
            {
                return await items.FindOpenAsync(kind, subject, cancellationToken);
            }

            await moments.BeforeAsync();
            var item = await items.FindOpenAsync(kind, subject, cancellationToken);
            await moments.AfterAsync();
            return item;
        }

        public Task<IReadOnlyList<AttentionItem>> ListOpenForSubjectAsync(AttentionSubject subject, CancellationToken cancellationToken) => items.ListOpenForSubjectAsync(subject, cancellationToken);

        public Task<AttentionItem?> FindLastResolvedAsync(string kind, AttentionSubject subject, CancellationToken cancellationToken) => items.FindLastResolvedAsync(kind, subject, cancellationToken);

        public Task<IReadOnlyList<AttentionItem>> ListOpenAsync(CancellationToken cancellationToken) => items.ListOpenAsync(cancellationToken);

        public Task<IReadOnlyList<AttentionItem>> ListResolvedSinceAsync(DateTime resolvedSince, CancellationToken cancellationToken) => items.ListResolvedSinceAsync(resolvedSince, cancellationToken);

        public Task<IReadOnlyList<AttentionItem>> ListResolvedBeforeAsync(DateTime resolvedBefore, CancellationToken cancellationToken) => items.ListResolvedBeforeAsync(resolvedBefore, cancellationToken);

        public void Add(AttentionItem item) => items.Add(item);

        public void Remove(AttentionItem item) => items.Remove(item);

        public void Forget() => items.Forget();
    }
}

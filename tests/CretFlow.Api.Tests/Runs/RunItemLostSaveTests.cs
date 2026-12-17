using CretFlow.Api.Data;
using CretFlow.Api.Runs;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Runs;

// S-055: the save of a run's item after its write to the target. A save that loses once is made again on what is
// stored (AttentionAnswerRaceTests); one that loses a second time ends the run past the executor, before anything of
// the item or the run's end is stored. The cursor stays, so the next run applies the item once more: the target is
// written to again for it (at least once, as DEC-003 says), and the item is stored once.
public sealed class RunItemLostSaveTests : IDisposable
{
    private readonly Losses _losses = new();
    private readonly RunWorld _world;

    public RunItemLostSaveTests()
    {
        _world = new RunWorld(application => application.WithServices(services =>
            services.AddScoped<IUnitOfWork>(provider => new LosingUnitOfWork(_losses, provider.GetRequiredService<CretFlowDbContext>()))));
    }

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task Run_AnItemsSaveLosesTwice_EndsTheRunAndTheNextRunStoresTheItemOnce()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-a", "Contoso planning", RunWorld.At(14, 10)));
        _losses.Next = 2;

        // Act
        var thrown = await Record.ExceptionAsync(() => _world.RunAsync(flowId));
        var linksAfterTheLoss = await _world.LinksAsync(flowId);
        var runsAfterTheLoss = await _world.RunsAsync(flowId);
        var cursorAfterTheLoss = (await _world.FlowAsync(flowId)).CursorJson;
        var next = Assert.IsType<RunExecution.Finished>(await _world.RunAsync(flowId));

        // Assert
        Assert.IsType<ConcurrentUpdateException>(thrown);
        Assert.Equal(0, _losses.Next);
        Assert.Empty(linksAfterTheLoss);
        Assert.Empty(runsAfterTheLoss);
        Assert.Null(cursorAfterTheLoss);
        Assert.Equal(RunOutcome.Succeeded, next.Outcome);
        Assert.Equal(2, _world.Target.Requests.Count(request => request.SourceKey == "event-a"));
        Assert.Single(_world.Target.Events);
        var link = Assert.Single(await _world.LinksAsync(flowId));
        Assert.Equal((RunItemAction.Created, (Guid?)link.Id), (Assert.Single(await _world.ItemsAsync(next.RunId)).Action, Assert.Single(await _world.ItemsAsync(next.RunId)).LinkId));
        Assert.Equal("cursor-1", (await _world.FlowAsync(flowId)).CursorJson);
        Assert.Empty(await _world.RetryItemsAsync(flowId));
    }

    // How many of the next saves that store a new link lose, as if another writer had saved a row they change.
    private sealed class Losses
    {
        private int _next;

        public int Next
        {
            get => Volatile.Read(ref _next);
            set => Volatile.Write(ref _next, value);
        }

        public bool TakeOne()
        {
            while (true)
            {
                var next = Next;
                if (next == 0)
                {
                    return false;
                }

                if (Interlocked.CompareExchange(ref _next, next - 1, next) == next)
                {
                    return true;
                }
            }
        }
    }

    private sealed class LosingUnitOfWork(Losses losses, CretFlowDbContext database) : IUnitOfWork
    {
        private readonly IUnitOfWork _inner = database;

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            database.ChangeTracker.DetectChanges();
            return database.ChangeTracker.Entries<Link>().Any(entry => entry.State is EntityState.Added) && losses.TakeOne()
                ? throw new ConcurrentUpdateException(new DbUpdateConcurrencyException("Another writer saved the row first."))
                : _inner.SaveChangesAsync(cancellationToken);
        }

        public void DiscardChanges() => _inner.DiscardChanges();
    }
}

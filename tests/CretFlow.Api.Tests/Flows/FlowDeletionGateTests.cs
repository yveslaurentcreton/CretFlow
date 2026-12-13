using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests.Flows;

// Deleting a flow changes which connections are used, so the delete and the deletion run's final removal of the flow
// check and write under the ConnectionUseGate (S-050), as creating a flow, saving a definition and removing a connection
// do (S-027): a creation that starts between the delete's checks and its save waits for the delete, and then finds the
// source free.
public sealed class FlowDeletionGateTests : IDisposable
{
    // How long the delete holds still before its save, to give a creation that does not wait for the gate the time to
    // pass its checks. A creation that waits never ends in this time; only a missing gate makes the test fail.
    private static readonly TimeSpan HeldStill = TimeSpan.FromMilliseconds(250);

    private readonly TestDirectory _directory = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly SaveHook _hook = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task DeleteKeep_FlowCreatedOnTheSameSourceBetweenTheChecksAndTheSave_TheCreationWaitsAndFindsTheSourceFree()
    {
        // Arrange
        using var application = Application();
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);
        var flowId = await CreateAsync(application, "Contoso mirror", sourceId, targetId);
        Task<CreateFlowOutcome>? creation = null;
        _hook.BeforeNextSave = () =>
        {
            creation = CreateOutcomeAsync(application, "Contoso again", sourceId, targetId);
            ((IAsyncResult)creation).AsyncWaitHandle.WaitOne(HeldStill);
        };

        // Act
        var deleted = await UseAsync<DeleteFlow, FlowDeletionOutcome>(application, useCase => useCase.ExecuteAsync(flowId, DeletionChoice.Keep, TestContext.Current.CancellationToken));
        var created = await creation!;

        // Assert
        Assert.IsType<FlowDeletionOutcome.Deleted>(deleted);
        Assert.IsType<CreateFlowOutcome.Created>(created);
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM Flows"));
    }

    [Fact]
    public async Task DeletionRun_FlowCreatedOnTheSameSourceBetweenTheLastRemovalAndTheFlowsRemoval_TheCreationWaitsAndFindsTheSourceFree()
    {
        // Arrange: a flow with no mirror left, whose removal is due: the deletion run's first save removes the flow.
        using var application = Application();
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);
        var flowId = await CreateAsync(application, "Contoso mirror", sourceId, targetId);
        Assert.IsType<FlowDeletionOutcome.RemovalStarted>(await UseAsync<DeleteFlow, FlowDeletionOutcome>(application, useCase => useCase.ExecuteAsync(flowId, DeletionChoice.Remove, TestContext.Current.CancellationToken)));
        Task<CreateFlowOutcome>? creation = null;
        _hook.BeforeNextSave = () =>
        {
            creation = CreateOutcomeAsync(application, "Contoso again", sourceId, targetId);
            ((IAsyncResult)creation).AsyncWaitHandle.WaitOne(HeldStill);
        };

        // Act
        var end = await UseAsync<DeletionRun, DeletionRunEnd>(application, useCase => useCase.ExecuteAsync(flowId, TestContext.Current.CancellationToken));
        var created = await creation!;

        // Assert
        Assert.Equal(DeletionRunEnd.Deleted, end);
        Assert.IsType<CreateFlowOutcome.Created>(created);
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM Flows"));
    }

    private static async Task<Guid> CreateAsync(CretFlowApplication application, string name, Guid sourceId, Guid targetId) =>
        Assert.IsType<CreateFlowOutcome.Created>(await CreateOutcomeAsync(application, name, sourceId, targetId)).Flow.Id;

    private static Task<CreateFlowOutcome> CreateOutcomeAsync(CretFlowApplication application, string name, Guid sourceId, Guid targetId) =>
        UseAsync<CreateFlow, CreateFlowOutcome>(application, useCase =>
            useCase.ExecuteAsync(new CreateFlowCommand(name, sourceId, targetId, Settings: null), TestContext.Current.CancellationToken));

    private static async Task<TResult> UseAsync<TUseCase, TResult>(CretFlowApplication application, Func<TUseCase, Task<TResult>> use)
        where TUseCase : notnull
    {
        await using var scope = application.Services.CreateAsyncScope();
        return await use(scope.ServiceProvider.GetRequiredService<TUseCase>());
    }

    // No scheduler: the test starts the deletion run itself.
    private CretFlowApplication Application() =>
        new CretFlowApplication(_directory)
            .WithSyntheticProfiles()
            .WithTimeProvider(_clock)
            .WithoutHostedService<FlowScheduler>()
            .WithServices(services => services.AddScoped<IUnitOfWork>(provider => new HookedUnitOfWork(provider.GetRequiredService<CretFlowDbContext>(), _hook)));

    private sealed class SaveHook
    {
        private Action? _beforeNextSave;

        // Runs once, before the next save of any scope.
        public Action? BeforeNextSave
        {
            set => _beforeNextSave = value;
        }

        public void Run() => Interlocked.Exchange(ref _beforeNextSave, null)?.Invoke();
    }

    private sealed class HookedUnitOfWork(IUnitOfWork database, SaveHook hook) : IUnitOfWork
    {
        private readonly IUnitOfWork _database = database;
        private readonly SaveHook _hook = hook;

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            _hook.Run();
            return _database.SaveChangesAsync(cancellationToken);
        }

        public void DiscardChanges() => _database.DiscardChanges();
    }
}

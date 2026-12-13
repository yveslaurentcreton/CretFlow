using System.Net;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Connectors.Microsoft365;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests.Flows;

// One flow per source connection (REQ-015) on every write that decides which connections a flow uses: creating a flow
// and saving its definition. Those writes and the removal of a connection each check and write as one step, so none of
// them lands between another one's check and its write.
public sealed class FlowSourceTests : IDisposable
{
    private readonly TestDirectory _directory = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly SaveHook _hook = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task SaveDefinition_TriggerMovedOntoTheSourceOfAnotherFlow_IsRefusedNamingThatFlowAndKeepsTheDefinition()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, sourceId, _, definition) = await FlowSeed.MirrorAsync(application);
        var otherSourceId = await FlowSeed.Microsoft365Async(application, "Northwind Traders", Microsoft365Scopes.CalendarsReadBasic);
        var otherTargetId = await FlowSeed.GoogleAsync(application, "Northwind Traders target");
        var otherId = await FlowSeed.FlowAsync(application, FlowSeed.Definition(otherSourceId, otherTargetId), "Northwind Traders mirror");
        definition["nodes"]![0]!["connectionId"] = otherSourceId;

        // Act
        using var response = await FlowDefinitionEndpointsTests.SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await FlowManagementSeed.JsonAsync(response);
        Assert.Equal("sourceInUse", problem.GetProperty("reason").GetString());
        Assert.Equal((otherId, "Northwind Traders mirror"), (problem.GetProperty("flowId").GetGuid(), problem.GetProperty("flowName").GetString()));
        var stored = await FlowDefinitionEndpointsTests.GetFlowAsync(browser, flowId);
        Assert.Equal(1, stored.GetProperty("version").GetInt64());
        Assert.Equal(sourceId, stored.GetProperty("definition").GetProperty("nodes")[0].GetProperty("connectionId").GetGuid());
    }

    // The removal of the source starts after the creation checked its connections and before it saved: it waits for
    // the creation and then finds the connection in use, so no flow is left on a removed connection.
    [Fact]
    public async Task Create_SourceRemovedBetweenTheChecksAndTheSave_TheRemovalWaitsAndIsRefused()
    {
        // Arrange
        using var application = Application();
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);
        Task<RemoveConnectionOutcome>? removal = null;
        _hook.BeforeNextSave = () => removal = UseAsync<RemoveConnection, RemoveConnectionOutcome>(application, useCase => useCase.ExecuteAsync(sourceId, TestContext.Current.CancellationToken));

        // Act
        var created = await UseAsync<CreateFlow, CreateFlowOutcome>(application, useCase =>
            useCase.ExecuteAsync(new CreateFlowCommand("Contoso mirror", sourceId, targetId, Settings: null), TestContext.Current.CancellationToken));
        var removed = await removal!;

        // Assert
        Assert.IsType<CreateFlowOutcome.Created>(created);
        Assert.IsType<RemoveConnectionOutcome.InUse>(removed);
        Assert.Equal(2L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM Connections"));
    }

    // A flow created on a source after a save moved another flow onto it, but before that save was written: the creation
    // waits for the save and is then refused, so the source still feeds one flow.
    [Fact]
    public async Task SaveDefinition_FlowCreatedOnTheSameSourceBetweenTheChecksAndTheSave_TheCreationWaitsAndIsRefused()
    {
        // Arrange
        using var application = Application();
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        var (otherSourceId, otherTargetId) = await FlowManagementSeed.ConnectionsAsync(application, "Northwind Traders", "Northwind Traders target");
        definition["nodes"]![0]!["connectionId"] = otherSourceId;
        Task<CreateFlowOutcome>? creation = null;
        _hook.BeforeNextSave = () => creation = UseAsync<CreateFlow, CreateFlowOutcome>(application, useCase =>
            useCase.ExecuteAsync(new CreateFlowCommand("Northwind Traders mirror", otherSourceId, otherTargetId, Settings: null), TestContext.Current.CancellationToken));

        // Act
        var saved = await UseAsync<SaveFlowDefinition, SaveFlowDefinitionOutcome>(application, useCase =>
            useCase.ExecuteAsync(flowId, FlowDefinition.FromJson(definition.ToJsonString()), expectedVersion: 1, TestContext.Current.CancellationToken));
        var created = await creation!;

        // Assert
        Assert.IsType<SaveFlowDefinitionOutcome.Saved>(saved);
        var refused = Assert.IsType<CreateFlowOutcome.SourceInUse>(created);
        Assert.Equal(flowId, refused.FlowId);
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM Flows"));
    }

    private static async Task<TResult> UseAsync<TUseCase, TResult>(CretFlowApplication application, Func<TUseCase, Task<TResult>> use)
        where TUseCase : notnull
    {
        await using var scope = application.Services.CreateAsyncScope();
        return await use(scope.ServiceProvider.GetRequiredService<TUseCase>());
    }

    private CretFlowApplication Application() =>
        new CretFlowApplication(_directory)
            .WithSyntheticProfiles()
            .WithTimeProvider(_clock)
            .WithServices(services => services.AddScoped<IUnitOfWork>(provider => new HookedUnitOfWork(provider.GetRequiredService<CretFlowDbContext>(), _hook)));

    private sealed class SaveHook
    {
        private Action? _beforeNextSave;

        // Runs once, before the next save of any scope, without being awaited.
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

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Flows;

// Flow.Version is the concurrency token, as Connection.Version is: two saves of one flow read at the same version end
// in one success and one loss, and the definition endpoint answers the loss with 409 rather than overwriting.
public sealed class FlowConcurrencyTests : IDisposable
{
    private readonly TestDirectory _directory = new();
    private readonly Interference _interference = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task SaveChanges_TwoWritersOfOneFlowReadAtTheSameVersion_TheFirstSucceedsAndTheSecondThrows()
    {
        // Arrange: the flow is enabled on the real clock, so no scheduled run may save it beside the test.
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles().WithoutHostedService<FlowScheduler>();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, _) = await FlowSeed.MirrorAsync(application);
        await using var first = application.Services.CreateAsyncScope();
        await using var second = application.Services.CreateAsyncScope();
        var firstFlow = await first.ServiceProvider.GetRequiredService<IFlowRepository>().FindAsync(flowId, TestContext.Current.CancellationToken);
        var secondFlow = await second.ServiceProvider.GetRequiredService<IFlowRepository>().FindAsync(flowId, TestContext.Current.CancellationToken);
        firstFlow!.Enable(DateTime.UtcNow);
        secondFlow!.StartDeleting(DeletionChoice.Keep);

        // Act
        await first.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        var lost = await Record.ExceptionAsync(() => second.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken));

        // Assert
        Assert.IsType<ConcurrentUpdateException>(lost);
        var stored = await FlowDefinitionEndpointsTests.GetFlowAsync(browser, flowId);
        Assert.Equal("active", stored.GetProperty("state").GetString());
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT Version FROM Flows"));
    }

    // Another writer, such as a run that recorded itself, saved the flow between this save's read and its save.
    [Fact]
    public async Task SaveDefinition_FlowSavedByAnotherWriterOnce_IsSavedOnFreshData()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        FlowSeed.NodeSettings(definition, "source")["daysAhead"] = 90;
        _interference.Statement = "UPDATE Flows SET Version = Version + 1";
        _interference.Remaining = 1;

        // Act
        using var response = await FlowDefinitionEndpointsTests.SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, (await FlowDefinitionEndpointsTests.GetFlowAsync(browser, flowId)).GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task SaveDefinition_FlowSavedByAnotherWriterTwice_AnswersConflictAndKeepsTheDefinition()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        FlowSeed.NodeSettings(definition, "source")["daysAhead"] = 90;
        _interference.Statement = "UPDATE Flows SET Version = Version + 1";
        _interference.Remaining = 2;

        // Act
        using var response = await FlowDefinitionEndpointsTests.SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("flowChanged", (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("reason").GetString());
        Assert.Equal(1, (await FlowDefinitionEndpointsTests.GetFlowAsync(browser, flowId)).GetProperty("version").GetInt64());
    }

    // Two owners' saves of one version: the other one's save lands between this one's read and its save, so this one
    // loses and is answered 409, and the other one's definition stays.
    [Fact]
    public async Task SaveDefinition_AnotherDefinitionSavedInBetween_AnswersVersionChangedAndKeepsTheOther()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        FlowSeed.NodeSettings(definition, "source")["daysAhead"] = 90;
        _interference.Statement = "UPDATE Flows SET Version = Version + 1, DefinitionVersion = 2, DefinitionJson = replace(DefinitionJson, '\"daysAhead\":120', '\"daysAhead\":60')";
        _interference.Remaining = 1;

        // Act
        using var response = await FlowDefinitionEndpointsTests.SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("versionChanged", (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("reason").GetString());
        var stored = await FlowDefinitionEndpointsTests.GetFlowAsync(browser, flowId);
        Assert.Equal(2, stored.GetProperty("version").GetInt64());
        Assert.Equal(60, stored.GetProperty("definition").GetProperty("nodes")[0].GetProperty("settings").GetProperty("daysAhead").GetInt32());
    }

    // The other owner's save is a whole save: it also keeps version 1 under FlowVersions, the row this save would add
    // too. The loss must still be the version check's 409, not a key violation.
    [Fact]
    public async Task SaveDefinition_AnotherDefinitionWithItsEarlierVersionSavedInBetween_AnswersVersionChanged()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        FlowSeed.NodeSettings(definition, "source")["daysAhead"] = 90;
        _interference.Statement = """
            INSERT INTO FlowVersions (FlowId, Version, SavedAt, DefinitionJson) SELECT Id, DefinitionVersion, DefinitionSavedAt, DefinitionJson FROM Flows;
            UPDATE Flows SET Version = Version + 1, DefinitionVersion = 2, DefinitionJson = replace(DefinitionJson, '"daysAhead":120', '"daysAhead":60');
            """;
        _interference.Remaining = 1;

        // Act
        using var response = await FlowDefinitionEndpointsTests.SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("versionChanged", (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("reason").GetString());
        Assert.Equal(60, (await FlowDefinitionEndpointsTests.GetFlowAsync(browser, flowId)).GetProperty("definition").GetProperty("nodes")[0].GetProperty("settings").GetProperty("daysAhead").GetInt32());
    }

    private CretFlowApplication Application() =>
        new CretFlowApplication(_directory)
            .WithSyntheticProfiles()
            .WithServices(services => services.AddScoped<IUnitOfWork>(provider => new InterferedUnitOfWork(provider.GetRequiredService<CretFlowDbContext>(), _interference, _directory)));

    private sealed class Interference
    {
        public int Remaining { get; set; }

        public string Statement { get; set; } = "";
    }

    // Before each of the next saves, another writer runs the statement on the database file.
    private sealed class InterferedUnitOfWork(IUnitOfWork database, Interference interference, TestDirectory directory) : IUnitOfWork
    {
        private readonly IUnitOfWork _database = database;
        private readonly Interference _interference = interference;
        private readonly TestDirectory _directory = directory;

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            if (_interference.Remaining > 0)
            {
                _interference.Remaining--;
                SqliteFile.Execute(_directory.DatabasePath, _interference.Statement);
            }

            return _database.SaveChangesAsync(cancellationToken);
        }

        public void DiscardChanges() => _database.DiscardChanges();
    }
}

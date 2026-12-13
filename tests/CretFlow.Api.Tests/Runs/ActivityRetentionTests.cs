using System.Net;
using System.Text.Json;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Runs;

// The daily retention of the activity history (REQ-059) and of earlier flow versions.
public sealed class ActivityRetentionTests : IDisposable
{
    private const string Subject = "Contoso quarterly budget review";
    private const string Location = "Fabrikam meeting room Aurora";
    private const string MovedLocation = "Northwind Traders hall Borealis";

    private readonly RunWorld _world = new();

    public void Dispose() => _world.Dispose();

    // REQ-059, first scenario, at the boundary: a minute past the 30 days and a minute before them.
    [Fact]
    public async Task Retention_ItemOlderThanARetentionOf30Days_KeepsItsChangedTimeAndLosesItsTitleAndTitleAndLocationValues()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        var meeting = SyntheticSource.Event("event-1", Subject, RunWorld.At(14, 10)) with { LocationDisplayName = Location };
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(meeting));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert(meeting with { LocationDisplayName = MovedLocation, StartUtc = RunWorld.At(14, 11), EndUtc = RunWorld.At(14, 11, 30) }));
        var old = (await _world.RunAsync(flowId)).RunId();
        var recent = (await _world.RunAsync(flowId)).RunId();
        await ShapedFlow.AgeRunAsync(_world, old, TimeSpan.FromDays(30) + TimeSpan.FromMinutes(1));
        await ShapedFlow.AgeRunAsync(_world, recent, TimeSpan.FromDays(30) - TimeSpan.FromMinutes(1));

        // Act
        await ShapedFlow.ApplyRetentionAsync(_world);

        // Assert
        var oldItem = Assert.Single(await _world.ItemsAsync(old));
        Assert.Null(oldItem.Title);
        Assert.Equal(
            [(RunItemFieldName.Time, null, "2026-12-14T10:00:00Z/2026-12-14T10:30:00Z"), (RunItemFieldName.Title, null, null), (RunItemFieldName.Location, null, null), (RunItemFieldName.ResponseState, null, "organizer")],
            Fields(oldItem));
        var recentItem = Assert.Single(await _world.ItemsAsync(recent));
        Assert.Equal(Subject, recentItem.Title);
        Assert.Equal(
            [(RunItemFieldName.Time, "2026-12-14T10:00:00Z/2026-12-14T10:30:00Z", "2026-12-14T11:00:00Z/2026-12-14T11:30:00Z"), (RunItemFieldName.Location, Location, MovedLocation)],
            Fields(recentItem));
        Assert.Equal(["RunItems.Title"], StoredContent.ColumnsHolding(_world.Directory, Subject));
        Assert.Equal(["RunItemFields.Before"], StoredContent.ColumnsHolding(_world.Directory, Location));
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var shown = (await HistoryApi.GetAsync(browser, $"/api/runs/{old}")).GetProperty("items")[0];
        Assert.Equal(JsonValueKind.Null, shown.GetProperty("title").ValueKind);
        Assert.Equal("2026-12-14T10:00:00Z/2026-12-14T10:30:00Z", shown.GetProperty("fields")[0].GetProperty("after").GetString());
    }

    // The history never shows a title past its retention, even before the daily job has cleared it.
    [Fact]
    public async Task Get_ItemOlderThanTheRetentionBeforeTheDailyJob_ShowsNoTitleAndNoTitleOrLocationValues()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(SyntheticSource.Event("event-1", Subject, RunWorld.At(14, 10)) with { LocationDisplayName = Location }));
        var runId = (await _world.RunAsync(flowId)).RunId();
        await ShapedFlow.AgeRunAsync(_world, runId, TimeSpan.FromDays(31));
        using var browser = await Browser.WithOwnerAsync(_world.Application);

        // Act
        var run = await HistoryApi.GetAsync(browser, $"/api/runs/{runId}");

        // Assert
        Assert.Equal(Subject, Assert.Single(await _world.ItemsAsync(runId)).Title);
        Assert.DoesNotContain(Subject, run.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(Location, run.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(["time", "title", "location", "responseState"], HistoryApi.Strings(run.GetProperty("items")[0].GetProperty("fields"), "field"));
    }

    // REQ-059, second scenario.
    [Fact]
    public async Task Run_RetentionOfZero_RecordsAndShowsNoTitleAndNoTitleOrLocationValues()
    {
        // Arrange
        await ShapedFlow.SetTitleRetentionAsync(_world, 0);
        var flowId = await ShapedFlow.ActiveAsync(_world);
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(SyntheticSource.Event("event-1", Subject, RunWorld.At(14, 10)) with { LocationDisplayName = Location }));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert(SyntheticSource.Event("event-1", Subject + ", moved", RunWorld.At(14, 11)) with { LocationDisplayName = MovedLocation }));

        // Act
        var created = (await _world.RunAsync(flowId)).RunId();
        var moved = (await _world.RunAsync(flowId)).RunId();

        // Assert
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        foreach (var runId in (Guid[])[created, moved])
        {
            var item = Assert.Single(await _world.ItemsAsync(runId));
            Assert.Null(item.Title);
            Assert.DoesNotContain(item.Fields, field => ReadActivityHistory.IsContent(field.Field));
            var shown = (await HistoryApi.GetAsync(browser, $"/api/runs/{runId}")).GetProperty("items")[0];
            Assert.Equal(JsonValueKind.Null, shown.GetProperty("title").ValueKind);
        }

        Assert.Empty((await HistoryApi.GetAsync(browser, "/api/runs/search?q=Contoso")).GetProperty("items").EnumerateArray());
    }

    // REQ-059, third scenario, at the boundary: a minute past the 180 days and a minute before them.
    [Fact]
    public async Task Retention_RunOlderThan180Days_IsRemovedWithItsNodesItemsAndFieldsAndAYoungerRunStays()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", Subject, RunWorld.At(14, 10)));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert("event-1", Subject, RunWorld.At(14, 11)));
        var old = (await _world.RunAsync(flowId)).RunId();
        var kept = (await _world.RunAsync(flowId)).RunId();
        await ShapedFlow.AgeRunAsync(_world, old, TimeSpan.FromDays(180) + TimeSpan.FromMinutes(1));
        await ShapedFlow.AgeRunAsync(_world, kept, TimeSpan.FromDays(180) - TimeSpan.FromMinutes(1));

        // Act
        await ShapedFlow.ApplyRetentionAsync(_world);

        // Assert
        Assert.Equal([kept], (await _world.RunsAsync(flowId)).Select(run => run.Id));
        Assert.Empty(await _world.ItemsAsync(old));
        Assert.Empty(await _world.NodesAsync(old));
        Assert.Single(await _world.ItemsAsync(kept));
        Assert.Equal(3, (await _world.NodesAsync(kept)).Count);
        Assert.Equal(1, await _world.ReadAsync(database => database.RunItems.SelectMany(item => item.Fields).CountAsync()));
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        Assert.Equal(HttpStatusCode.NotFound, await browser.StatusAsync(HttpMethod.Get, $"/api/runs/{old}"));
        Assert.Equal(HttpStatusCode.OK, await browser.StatusAsync(HttpMethod.Get, $"/api/runs/{kept}"));
    }

    // The rule decided in S-028: an earlier version goes 180 days after the version that replaced it was saved.
    [Fact]
    public async Task Retention_EarlierFlowVersions_DeletesThoseReplacedMoreThan180DaysAgo()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        await SaveDefinitionAsync(flowId, guardMinimum: 21);
        await SaveDefinitionAsync(flowId, guardMinimum: 22);
        await SaveDefinitionAsync(flowId, guardMinimum: 23);
        var now = _world.Clock.GetUtcNow().UtcDateTime;

        // Version 2 replaced version 1 a minute more than 180 days ago, version 3 replaced version 2 a minute less than
        // 180 days ago, and version 4 replaced version 3 now.
        await SavedAtAsync(flowId, version: 2, now.AddDays(-180).AddMinutes(-1));
        await SavedAtAsync(flowId, version: 3, now.AddDays(-180).AddMinutes(1));

        // Act
        await ShapedFlow.ApplyRetentionAsync(_world);

        // Assert
        var versions = await _world.ReadAsync(database => database.FlowVersions.Where(version => version.FlowId == flowId).OrderBy(version => version.Version).Select(version => version.Version).ToListAsync());
        Assert.Equal([2L, 3L], versions);
        Assert.Equal(4L, (await _world.FlowAsync(flowId)).DefinitionVersion);
    }

    // After the retention cleared the title and location an item recorded, the next update of that appointment cannot
    // know whether they changed: it must not record them as changed from empty.
    [Fact(Skip = "Needs a stored distinction between an empty and a cleared earlier value, a schema change; open (review of S-028).")]
    public async Task Run_UpdateAfterTheRetentionClearedTheEarlierTitle_RecordsNoTitleChangedFromEmpty()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        var meeting = SyntheticSource.Event("event-1", Subject, RunWorld.At(14, 10)) with { LocationDisplayName = Location };
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(meeting));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert(meeting with { StartUtc = RunWorld.At(14, 11), EndUtc = RunWorld.At(14, 11, 30) }));
        var created = (await _world.RunAsync(flowId)).RunId();
        await ShapedFlow.AgeRunAsync(_world, created, TimeSpan.FromDays(31));
        await ShapedFlow.ApplyRetentionAsync(_world);

        // Act
        var moved = (await _world.RunAsync(flowId)).RunId();

        // Assert
        var item = Assert.Single(await _world.ItemsAsync(moved));
        Assert.DoesNotContain(item.Fields, field => ReadActivityHistory.IsContent(field.Field) && field.Before is null);
    }

    // The newest earlier version is replaced by the flow's current definition: it goes 180 days after that was saved,
    // and the current definition always stays. A second pass removes nothing more.
    [Fact]
    public async Task Retention_EarlierVersionReplacedByTheCurrentDefinition_IsDeletedAfter180DaysAndTheCurrentStays()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        await SaveDefinitionAsync(flowId, guardMinimum: 21);
        var savedAt = _world.Clock.GetUtcNow().UtcDateTime.AddDays(-180).AddMinutes(-1);
        await _world.ReadAsync(database => database.Flows.Where(flow => flow.Id == flowId).ExecuteUpdateAsync(setters => setters.SetProperty(flow => flow.DefinitionSavedAt, savedAt), TestContext.Current.CancellationToken));

        // Act
        await ShapedFlow.ApplyRetentionAsync(_world);
        await ShapedFlow.ApplyRetentionAsync(_world);

        // Assert
        Assert.Empty(await _world.ReadAsync(database => database.FlowVersions.Where(version => version.FlowId == flowId).ToListAsync()));
        Assert.Equal(2L, (await _world.FlowAsync(flowId)).DefinitionVersion);
    }

    // Once a day under the lease: here the run at the start of an instance that holds it.
    [Fact]
    public async Task Service_StartOfAnInstanceThatHoldsTheLease_AppliesTheRetention()
    {
        // Arrange
        using var world = new RunWorld(null, typeof(ActivityRetentionService));
        var flowId = await ShapedFlow.ActiveAsync(world);
        world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", Subject, RunWorld.At(14, 10)));
        var old = (await world.RunAsync(flowId)).RunId();
        await ShapedFlow.AgeRunAsync(world, old, TimeSpan.FromDays(181));
        world.Application.Dispose();

        // Act
        using var restarted = world.StartApplication(world.Directory);

        // Assert
        await Eventually.WaitUntilAsync("the retention at the start to delete the old run", async cancellationToken =>
        {
            await using var scope = restarted.Services.CreateAsyncScope();
            return !await scope.ServiceProvider.GetRequiredService<CretFlowDbContext>().Runs.AnyAsync(run => run.Id == old, cancellationToken);
        });
    }

    // The retention writes only while this instance holds the lease; the history is read without it.
    [Fact]
    public async Task Retention_InstanceWithoutTheLease_RemovesNothingAndTheHistoryIsStillRead()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", Subject, RunWorld.At(14, 10)));
        var old = (await _world.RunAsync(flowId)).RunId();
        await ShapedFlow.AgeRunAsync(_world, old, TimeSpan.FromDays(181));
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        await _world.Application.Services.GetRequiredService<InstanceLeaseHolder>().ReleaseAsync(TestContext.Current.CancellationToken);

        // Act
        await ShapedFlow.ApplyRetentionAsync(_world);

        // Assert
        Assert.Equal([old], (await _world.RunsAsync(flowId)).Select(run => run.Id));
        Assert.Equal(Subject, Assert.Single(await _world.ItemsAsync(old)).Title);
        Assert.Equal(old, Assert.Single(await HistoryApi.EntriesAsync(browser)).GetProperty("id").GetGuid());
    }

    // After the daily job, the cleared titles and locations, and the texts of a deleted run, must be gone from the files
    // on disk once the application has stopped: no copy in a free page, in the free space of a page or in the
    // write-ahead log. Many items, so that the cleared and deleted rows share their pages with rows that stay.
    [Fact(Skip = "Fails until the database connections turn on secure_delete, which is a decision still open (review of S-028).")]
    public async Task Retention_AfterTheApplicationStopped_LeavesNoClearedOrDeletedTextInTheDataFiles()
    {
        // Arrange
        const int Events = 40;
        var flowId = await ShapedFlow.ActiveAsync(_world);
        string Text(string kind, int number) => $"{kind} {number:D2} {Subject}";
        _world.Source.Batch(null, "cursor-1", [.. Enumerable.Range(1, Events).Select(number => SyntheticSource.Upsert(SyntheticSource.Event($"old-{number}", Text("Removed", number), RunWorld.At(14, 10)) with { LocationDisplayName = Text("Removed room", number) }))]);
        _world.Source.Batch("cursor-1", "cursor-2", [.. Enumerable.Range(1, Events).Select(number => SyntheticSource.Upsert(SyntheticSource.Event($"cleared-{number}", Text("Cleared", number), RunWorld.At(15, 10)) with { LocationDisplayName = Text("Cleared room", number) }))]);
        _world.Source.Batch("cursor-2", "cursor-3", [.. Enumerable.Range(1, Events).Select(number => SyntheticSource.Upsert(SyntheticSource.Event($"kept-{number}", Text("Kept", number), RunWorld.At(16, 10)) with { LocationDisplayName = Text("Kept room", number) }))]);
        var removed = (await _world.RunAsync(flowId)).RunId();
        var cleared = (await _world.RunAsync(flowId)).RunId();
        await _world.RunAsync(flowId);
        await ShapedFlow.AgeRunAsync(_world, removed, TimeSpan.FromDays(181));
        await ShapedFlow.AgeRunAsync(_world, cleared, TimeSpan.FromDays(31));

        // As after days of running: the texts are in the database file itself, not only in the write-ahead log.
        SqliteFile.Execute(_world.Directory.DatabasePath, "PRAGMA wal_checkpoint(TRUNCATE);");
        Assert.True(StoredContent.FileContains(_world.Directory.DatabasePath, Text("Removed", 1)));
        Assert.True(StoredContent.FileContains(_world.Directory.DatabasePath, Text("Cleared", 1)));

        // Act
        await ShapedFlow.ApplyRetentionAsync(_world);
        _world.Application.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        // Assert
        Assert.NotEmpty(StoredContent.ColumnsHolding(_world.Directory, Text("Kept", 1)));
        var files = StoredContent.Files(_world.Directory);
        var survivors = (from kind in (string[])["Removed", "Removed room", "Cleared", "Cleared room"]
                         from number in Enumerable.Range(1, Events)
                         from file in files
                         where StoredContent.FileContains(file, Text(kind, number))
                         group number by $"{Path.GetFileName(file)}, {kind}" into found
                         select $"{found.Key}: {found.Count()} of {Events}").ToList();
        Assert.True(survivors.Count == 0, "Texts the retention removed are still in the data files: " + string.Join("; ", survivors));
    }

    private async Task SaveDefinitionAsync(Guid flowId, int guardMinimum)
    {
        await using var scope = _world.Application.Services.CreateAsyncScope();
        var flows = scope.ServiceProvider.GetRequiredService<IFlowRepository>();
        var flow = (await flows.FindAsync(flowId, TestContext.Current.CancellationToken))!;
        var earlier = flow.SaveDefinition(FlowDefinition.FromJson(ShapedFlow.Definition(guardMinimum: guardMinimum).ToJsonString()), _world.Clock.GetUtcNow().UtcDateTime);
        flows.AddVersion(earlier!);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private Task<int> SavedAtAsync(Guid flowId, long version, DateTime savedAt) =>
        _world.ReadAsync(database => database.FlowVersions
            .Where(stored => stored.FlowId == flowId && stored.Version == version)
            .ExecuteUpdateAsync(setters => setters.SetProperty(stored => stored.SavedAt, savedAt), TestContext.Current.CancellationToken));

    private static List<(RunItemFieldName, string?, string?)> Fields(RunItem item) =>
        [.. item.Fields.OrderBy(field => field.Field).Select(field => (field.Field, field.Before, field.After))];
}

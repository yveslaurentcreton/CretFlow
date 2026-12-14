using System.Net;
using System.Text.Json;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using CretFlow.Connectors.Flows;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Runs;

// The daily retention of the activity history (REQ-059) and of earlier flow versions.
public sealed class ActivityRetentionTests : IDisposable
{
    private const string Subject = "Contoso quarterly budget review";
    private const string Location = "Fabrikam meeting room Aurora";
    private const string MovedLocation = "Northwind Traders hall Borealis";

    private const int RemovableEvents = 40;

    private readonly RunWorld _world = new();
    private Guid _removed;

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
        Assert.Equal(
            [true, false, false, true],
            run.GetProperty("items")[0].GetProperty("fields").EnumerateArray().Select(field => field.GetProperty("beforeKept").GetBoolean()));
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
    // The generation a removal keeps (S-048) is forgotten 180 days after the removal, so the table does not grow with
    // every appointment ever removed; a mirror that comes back after that walks from its first id once more.
    [Fact]
    public async Task Retention_GenerationOfAMirrorRemovedMoreThan180DaysAgo_IsForgottenAndAYoungerOneStays()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        var now = _world.Clock.GetUtcNow().UtcDateTime;
        await _world.ReadAsync(async database =>
        {
            database.RemovedMirrors.Add(new RemovedMirror(flowId, "event-old", 3, now - ApplyActivityRetention.RemovedMirrorRetention - TimeSpan.FromMinutes(1)));
            database.RemovedMirrors.Add(new RemovedMirror(flowId, "event-young", 2, now - ApplyActivityRetention.RemovedMirrorRetention + TimeSpan.FromMinutes(1)));
            return await database.SaveChangesAsync(TestContext.Current.CancellationToken);
        });

        // Act
        await ShapedFlow.ApplyRetentionAsync(_world);

        // Assert
        var kept = await _world.ReadAsync(database => database.RemovedMirrors.AsNoTracking().ToListAsync());
        Assert.Equal([("event-young", 2)], kept.Select(removed => (removed.SourceKey, removed.Generation)));
        Assert.Equal(TimeSpan.FromDays(180), ApplyActivityRetention.RemovedMirrorRetention);
    }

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
    // know whether they changed: it records them as not kept before, never as changed from empty, and the answer says so.
    // A later change of the title is then recorded from that value.
    [Fact]
    public async Task Run_UpdateAfterTheRetentionClearedTheEarlierTitle_RecordsNoTitleChangedFromEmpty()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        var meeting = SyntheticSource.Event("event-1", Subject, RunWorld.At(14, 10)) with { LocationDisplayName = Location };
        var moved = meeting with { StartUtc = RunWorld.At(14, 11), EndUtc = RunWorld.At(14, 11, 30) };
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(meeting));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert(moved));
        _world.Source.Batch("cursor-2", "cursor-3", SyntheticSource.Upsert(moved with { Subject = Subject + ", moved" }));
        var created = (await _world.RunAsync(flowId)).RunId();
        await ShapedFlow.AgeRunAsync(_world, created, TimeSpan.FromDays(31));
        await ShapedFlow.ApplyRetentionAsync(_world);

        // Act
        var movedRun = (await _world.RunAsync(flowId)).RunId();
        var renamedRun = (await _world.RunAsync(flowId)).RunId();

        // Assert
        Assert.Equal(
            [(RunItemFieldName.Time, "2026-12-14T10:00:00Z/2026-12-14T10:30:00Z", "2026-12-14T11:00:00Z/2026-12-14T11:30:00Z", true), (RunItemFieldName.Title, null, Subject, false), (RunItemFieldName.Location, null, Location, false)],
            KeptFields(Assert.Single(await _world.ItemsAsync(movedRun))));
        Assert.Equal([(RunItemFieldName.Title, Subject, Subject + ", moved", true)], KeptFields(Assert.Single(await _world.ItemsAsync(renamedRun))));
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var fields = (await HistoryApi.GetAsync(browser, $"/api/runs/{movedRun}")).GetProperty("items")[0].GetProperty("fields");
        Assert.Equal(
            [("time", true), ("title", false), ("location", false)],
            fields.EnumerateArray().Select(field => (field.GetProperty("field").GetString(), field.GetProperty("beforeKept").GetBoolean())));
    }

    // Titles were off (retention 0) when the appointment was first recorded, then switched on: the earlier title was
    // never stored, so it is not kept, not empty.
    [Fact]
    public async Task Run_UpdateAfterTitlesWereOff_RecordsTheTitleAndLocationAsNotKeptBefore()
    {
        // Arrange
        await ShapedFlow.SetTitleRetentionAsync(_world, 0);
        var flowId = await ShapedFlow.ActiveAsync(_world);
        var meeting = SyntheticSource.Event("event-1", Subject, RunWorld.At(14, 10)) with { LocationDisplayName = Location };
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(meeting));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert(meeting with { StartUtc = RunWorld.At(14, 11), EndUtc = RunWorld.At(14, 11, 30) }));
        await _world.RunAsync(flowId);
        await ShapedFlow.SetTitleRetentionAsync(_world, 30);

        // Act
        var moved = (await _world.RunAsync(flowId)).RunId();

        // Assert
        var fields = KeptFields(Assert.Single(await _world.ItemsAsync(moved)));
        Assert.Contains((RunItemFieldName.Title, null, Subject, false), fields);
        Assert.Contains((RunItemFieldName.Location, null, Location, false), fields);
    }

    // A title past the retention that the daily job has not cleared yet is not kept either: the update records it as not
    // kept and copies no value past the retention into a new item.
    [Fact]
    public async Task Run_UpdateAfterTheRetentionPassedBeforeTheDailyJob_CopiesNoValuePastTheRetention()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        var meeting = SyntheticSource.Event("event-1", Subject, RunWorld.At(14, 10)) with { LocationDisplayName = Location };
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(meeting));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert(meeting with { Subject = Subject + ", moved", LocationDisplayName = MovedLocation }));
        var created = (await _world.RunAsync(flowId)).RunId();
        await ShapedFlow.AgeRunAsync(_world, created, TimeSpan.FromDays(31));

        // Act
        var renamed = (await _world.RunAsync(flowId)).RunId();

        // Assert
        Assert.Equal(
            [(RunItemFieldName.Title, null, Subject + ", moved", false), (RunItemFieldName.Location, null, MovedLocation, false)],
            KeptFields(Assert.Single(await _world.ItemsAsync(renamed))));
    }

    // The run retention deleted every earlier item of the link: nothing it recorded is kept, the time and answer
    // included.
    [Fact]
    public async Task Run_UpdateAfterTheEarlierItemsWereDeleted_RecordsEveryFieldAsNotKeptBefore()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        var meeting = SyntheticSource.Event("event-1", Subject, RunWorld.At(14, 10));
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(meeting));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert(meeting with { StartUtc = RunWorld.At(14, 11), EndUtc = RunWorld.At(14, 11, 30) }));
        var created = (await _world.RunAsync(flowId)).RunId();
        await ShapedFlow.AgeRunAsync(_world, created, TimeSpan.FromDays(181));
        await ShapedFlow.ApplyRetentionAsync(_world);

        // Act
        var moved = (await _world.RunAsync(flowId)).RunId();

        // Assert
        Assert.Equal(
            [(RunItemFieldName.Time, null, "2026-12-14T11:00:00Z/2026-12-14T11:30:00Z", false), (RunItemFieldName.Title, null, Subject, false), (RunItemFieldName.ResponseState, null, "organizer", false)],
            KeptFields(Assert.Single(await _world.ItemsAsync(moved))));
    }

    // The run retention deleted the creation, which recorded the title and location, while a later move kept its title:
    // what the stored items do not mention is not known to have been empty.
    [Fact]
    public async Task Run_UpdateAfterTheCreationWasDeletedAndALaterMoveKeptItsTitle_RecordsNoTitleOrLocationChangedFromEmpty()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        var meeting = SyntheticSource.Event("event-1", Subject, RunWorld.At(14, 10)) with { LocationDisplayName = Location };
        var moved = meeting with { StartUtc = RunWorld.At(14, 11), EndUtc = RunWorld.At(14, 11, 30) };
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(meeting));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert(moved));
        _world.Source.Batch("cursor-2", "cursor-3", SyntheticSource.Upsert(moved with { Subject = Subject + ", moved" }));
        var created = (await _world.RunAsync(flowId)).RunId();
        await _world.RunAsync(flowId);
        await ShapedFlow.AgeRunAsync(_world, created, TimeSpan.FromDays(181));
        await ShapedFlow.ApplyRetentionAsync(_world);

        // Act
        var renamed = (await _world.RunAsync(flowId)).RunId();

        // Assert
        Assert.Equal(
            [(RunItemFieldName.Title, null, Subject + ", moved", false), (RunItemFieldName.Location, null, Location, false), (RunItemFieldName.ResponseState, null, "organizer", false)],
            KeptFields(Assert.Single(await _world.ItemsAsync(renamed))));
    }

    // The newest earlier item is a failed write: it holds a title but records no field, so it does not say what the
    // location was. The location was added while titles were off.
    [Fact]
    public async Task Run_UpdateAfterAFailedWriteWithATitle_RecordsNoLocationChangedFromEmpty()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        var meeting = SyntheticSource.Event("event-1", Subject, RunWorld.At(14, 10));
        var located = meeting with { LocationDisplayName = Location };
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(meeting));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert(located));
        _world.Source.Batch("cursor-2", "cursor-3", SyntheticSource.Upsert(located with { StartUtc = RunWorld.At(14, 11), EndUtc = RunWorld.At(14, 11, 30) }));
        _world.Source.Batch("cursor-3", "cursor-4", SyntheticSource.Upsert(located with { StartUtc = RunWorld.At(14, 12), EndUtc = RunWorld.At(14, 12, 30) }));
        await _world.RunAsync(flowId);
        await ShapedFlow.SetTitleRetentionAsync(_world, 0);
        await _world.RunAsync(flowId);
        await ShapedFlow.SetTitleRetentionAsync(_world, 30);
        _world.Target.Script = (_, _) => Task.FromResult<ApplyOutcome?>(new ApplyOutcome.Failed("badRequest"));
        var failed = (await _world.RunAsync(flowId)).RunId();
        _world.Target.Script = null;

        // Act
        var moved = (await _world.RunAsync(flowId)).RunId();

        // Assert
        Assert.Equal(RunItemAction.Failed, Assert.Single(await _world.ItemsAsync(failed)).Action);
        var fields = KeptFields(Assert.Single(await _world.ItemsAsync(moved), item => item.Action == RunItemAction.Updated));
        Assert.Contains((RunItemFieldName.Location, null, Location, false), fields);
    }

    // A location added to an appointment that had none was empty before, and was kept as such.
    [Fact]
    public async Task Run_LocationAddedToAnAppointmentWithoutOne_RecordsItAsChangedFromEmpty()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        var meeting = SyntheticSource.Event("event-1", Subject, RunWorld.At(14, 10));
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(meeting));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert(meeting with { LocationDisplayName = Location }));
        await _world.RunAsync(flowId);

        // Act
        var located = (await _world.RunAsync(flowId)).RunId();

        // Assert
        Assert.Equal([(RunItemFieldName.Location, null, Location, true)], KeptFields(Assert.Single(await _world.ItemsAsync(located))));
    }

    // The job marks a cleared value as not kept, so that a longer retention set later does not show it as empty.
    [Fact]
    public async Task Retention_ClearedBeforeValue_IsNotKeptAlsoAfterTheRetentionGrows()
    {
        // Arrange
        var flowId = await ShapedFlow.ActiveAsync(_world);
        var meeting = SyntheticSource.Event("event-1", Subject, RunWorld.At(14, 10)) with { LocationDisplayName = Location };
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(meeting));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert(meeting with { LocationDisplayName = MovedLocation }));
        await _world.RunAsync(flowId);
        var moved = (await _world.RunAsync(flowId)).RunId();
        await ShapedFlow.AgeRunAsync(_world, moved, TimeSpan.FromDays(31));

        // Act
        await ShapedFlow.ApplyRetentionAsync(_world);
        await ShapedFlow.SetTitleRetentionAsync(_world, 365);

        // Assert
        Assert.Equal([(RunItemFieldName.Location, null, null, false)], KeptFields(Assert.Single(await _world.ItemsAsync(moved))));
        using var browser = await Browser.WithOwnerAsync(_world.Application);
        var field = Assert.Single((await HistoryApi.GetAsync(browser, $"/api/runs/{moved}")).GetProperty("items")[0].GetProperty("fields").EnumerateArray());
        Assert.False(field.GetProperty("beforeKept").GetBoolean());
    }

    private static List<(RunItemFieldName, string?, string?, bool)> KeptFields(RunItem item) =>
        [.. item.Fields.OrderBy(field => field.Field).Select(field => (field.Field, field.Before, field.After, field.BeforeKept))];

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
    [Fact]
    public async Task Retention_AfterTheApplicationStopped_LeavesNoClearedOrDeletedTextInTheDataFiles()
    {
        // Arrange
        await StoreRemovedClearedAndKeptRunsAsync();

        // Act
        await ShapedFlow.ApplyRetentionAsync(_world);
        _world.Application.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        // Assert
        Assert.NotEmpty(StoredContent.ColumnsHolding(_world.Directory, Removable("Kept", 1)));
        AssertNoRemovedText(DataFiles.Read(_world.Directory));
    }

    // The same while the application keeps running: the job ends with a checkpoint that empties the write-ahead log, so
    // neither the database file nor the log keeps an earlier copy of a page. The guard makes that checkpoint the only one.
    [Fact]
    public async Task Retention_WhileTheApplicationRuns_LeavesNoClearedOrDeletedTextInTheDatabaseOrItsLog()
    {
        // Arrange
        await StoreRemovedClearedAndKeptRunsAsync();
        using var guard = NoCheckpointOnClose();

        // Act
        await ShapedFlow.ApplyRetentionAsync(_world);

        // Assert
        Assert.NotEmpty(StoredContent.ColumnsHolding(_world.Directory, Removable("Kept", 1)));
        AssertNoRemovedText(DataFiles.Read(_world.Directory));
    }

    // A reader that holds an old snapshot keeps the checkpoint from emptying the log: the job neither fails nor waits for
    // it, and its next run empties the log. Two things make the reader's hold certain rather than likely: its snapshot
    // is shown to hold the removed text, so it began before the job deleted anything; and the files are searched while it
    // still holds that snapshot, because once it has closed, the close of the last connection checkpoints the log in the
    // job's place (a parallel test's pool clear closes this application's idle connections at any moment).
    [Fact]
    public async Task Retention_ReaderHoldingAnOldSnapshot_DoesNotFailOrBlockTheJobAndTheNextRunEmptiesTheLog()
    {
        // Arrange
        await StoreRemovedClearedAndKeptRunsAsync();
        using var guard = NoCheckpointOnClose();
        using var reader = SqliteFile.Open(_world.Directory.DatabasePath);
        using var snapshot = reader.BeginTransaction(deferred: true);
        var removedInTheSnapshot = CountTitles(reader, snapshot, Removable("Removed", 1));

        // Act
        var job = ShapedFlow.ApplyRetentionAsync(_world);
        var finished = await Task.WhenAny(job, Task.Delay(Eventually.Timeout, TestContext.Current.CancellationToken)) == job;
        var whileTheReaderHeld = finished && DataFiles.Read(_world.Directory).Any(file => StoredContent.Contains(file, Removable("Removed", 1)));
        snapshot.Commit();
        reader.Dispose();
        await job;
        await ShapedFlow.ApplyRetentionAsync(_world);

        // Assert
        Assert.True(removedInTheSnapshot == 1, "The reader's snapshot did not hold the removed run, so the test proves nothing.");
        Assert.True(finished, "The job waited for the reader.");
        Assert.Empty(await _world.ItemsAsync(_removed));
        Assert.True(whileTheReaderHeld, "The reader did not hold the log, so the test proves nothing.");
        Assert.Contains(_world.Application.Logs.Entries, entry => entry.Message.Contains("a reader kept the write-ahead log", StringComparison.Ordinal));
        AssertNoRemovedText(DataFiles.Read(_world.Directory));
    }

    // A backup made after the job holds none of what it removed; one made before keeps it until the backups' own
    // retention removes that backup (docs/mirror.md).
    [Fact]
    public async Task Backup_MadeAfterTheJob_HoldsNoClearedOrDeletedText()
    {
        // Arrange
        await StoreRemovedClearedAndKeptRunsAsync();
        await ShapedFlow.ApplyRetentionAsync(_world);

        // Act
        var backup = _world.Application.Services.GetRequiredService<DatabaseBackup>().BackUp(BackupKind.Manual);

        // Assert
        var path = Path.Combine(_world.Directory.BackupsDirectory, backup.FileName);
        Assert.True(StoredContent.FileContains(path, Removable("Kept", 1)));
        AssertNoRemovedText([new DataFile(backup.FileName, OpenFile.ReadAllBytes(path))]);
    }

    private static string Removable(string kind, int number) => $"{kind} {number:D2} {Subject}";

    // A connection of the test's own, outside the pool, that has read the database. While it is open no other connection
    // is the last one, so none checkpoints the write-ahead log when it closes, as one does when TestDirectory.Dispose in a
    // parallel test clears every pool. It holds no read transaction and so no read mark: the job's checkpoint can still
    // empty the log, and only that checkpoint can.
    private SqliteConnection NoCheckpointOnClose()
    {
        var connection = SqliteFile.Open(_world.Directory.DatabasePath);
        SqliteFile.Execute(connection, "SELECT COUNT(*) FROM sqlite_master;");
        return connection;
    }

    private static long CountTitles(SqliteConnection connection, SqliteTransaction transaction, string title)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM RunItems WHERE Title = $title";
        command.Parameters.AddWithValue("$title", title);
        return (long)command.ExecuteScalar()!;
    }

    // Three runs of RemovableEvents events each: one past the run retention, one past the title retention, one kept; then a
    // checkpoint, as after days of running, so the texts are in the database file itself and not only in the log.
    private async Task StoreRemovedClearedAndKeptRunsAsync()
    {
        var flowId = await ShapedFlow.ActiveAsync(_world);
        _world.Source.Batch(null, "cursor-1", Events("old", "Removed"));
        _world.Source.Batch("cursor-1", "cursor-2", Events("cleared", "Cleared"));
        _world.Source.Batch("cursor-2", "cursor-3", Events("kept", "Kept"));
        _removed = (await _world.RunAsync(flowId)).RunId();
        var cleared = (await _world.RunAsync(flowId)).RunId();
        await _world.RunAsync(flowId);
        await ShapedFlow.AgeRunAsync(_world, _removed, TimeSpan.FromDays(181));
        await ShapedFlow.AgeRunAsync(_world, cleared, TimeSpan.FromDays(31));
        SqliteFile.Execute(_world.Directory.DatabasePath, "PRAGMA wal_checkpoint(TRUNCATE);");
        Assert.True(StoredContent.FileContains(_world.Directory.DatabasePath, Removable("Removed", 1)));
        Assert.True(StoredContent.FileContains(_world.Directory.DatabasePath, Removable("Cleared", 1)));

        static SourceItem[] Events(string key, string kind) =>
            [.. Enumerable.Range(1, RemovableEvents).Select(number => SyntheticSource.Upsert(SyntheticSource.Event($"{key}-{number}", Removable(kind, number), RunWorld.At(14 + number % 3, 10)) with { LocationDisplayName = Removable(kind + " room", number) }))];
    }

    private static void AssertNoRemovedText(IReadOnlyCollection<DataFile> files)
    {
        Assert.NotEmpty(files);
        var survivors = (from kind in (string[])["Removed", "Removed room", "Cleared", "Cleared room"]
                         from number in Enumerable.Range(1, RemovableEvents)
                         from file in files
                         where StoredContent.Contains(file, Removable(kind, number))
                         group number by $"{file.Name}, {kind}" into found
                         select $"{found.Key}: {found.Count()} of {RemovableEvents}").ToList();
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

using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CretFlow.Api.Data;
using CretFlow.Api.Runs;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests.Flows;

// What the flow page needs of the API (S-054): renaming a flow in its save, its own counts on GET /api/flows/{id}, and
// its source connection, target connection and target calendar fixed once it has mirrors.
public sealed class FlowPageApiTests : IDisposable
{
    private readonly TestDirectory _directory = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    public void Dispose() => _directory.Dispose();

    // S-054, first criterion: a rename keeps the definition and its history; a save from an older version loses.
    [Fact]
    public async Task Rename_WithAChangedSetting_KeepsTheDefinitionAndItsHistoryAndASaveFromTheOlderVersionAnswersVersionChanged()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        FlowSeed.NodeSettings(definition, "source")["daysAhead"] = 90;

        // Act
        using var renamed = await SaveAsync(browser, flowId, definition, expectedVersion: 1, name: "  Fabrikam mirror  ");
        using var older = await SaveAsync(browser, flowId, definition, expectedVersion: 1, name: "Northwind Traders mirror");

        // Assert
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        var saved = await FlowManagementSeed.JsonAsync(renamed);
        Assert.Equal((2, "Fabrikam mirror"), (saved.GetProperty("version").GetInt64(), saved.GetProperty("name").GetString()));
        Assert.Equal(HttpStatusCode.Conflict, older.StatusCode);
        Assert.Equal("versionChanged", (await FlowManagementSeed.JsonAsync(older)).GetProperty("reason").GetString());
        var flow = await FlowDefinitionEndpointsTests.GetFlowAsync(browser, flowId);
        Assert.Equal(("Fabrikam mirror", 2), (flow.GetProperty("name").GetString(), flow.GetProperty("version").GetInt64()));
        Assert.True(JsonNode.DeepEquals(definition, JsonNode.Parse(flow.GetProperty("definition").GetRawText())));
        var versions = (await FlowManagementSeed.GetAsync(browser, $"/api/flows/{flowId}/versions")).GetProperty("versions");
        var earlier = Assert.Single(versions.EnumerateArray());
        Assert.Equal(1, earlier.GetProperty("version").GetInt64());
        Assert.Equal(120, earlier.GetProperty("definition").GetProperty("nodes")[0].GetProperty("settings").GetProperty("daysAhead").GetInt32());
    }

    // The name is not part of the definition: a rename alone is no new version of it, and keeps no earlier version.
    [Fact]
    public async Task Rename_Alone_KeepsTheVersionAndAddsNoEarlierVersion()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);

        // Act
        using var response = await SaveAsync(browser, flowId, definition, expectedVersion: 1, name: "Fabrikam mirror");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var flow = await FlowDefinitionEndpointsTests.GetFlowAsync(browser, flowId);
        Assert.Equal(("Fabrikam mirror", 1), (flow.GetProperty("name").GetString(), flow.GetProperty("version").GetInt64()));
        Assert.Empty((await FlowManagementSeed.GetAsync(browser, $"/api/flows/{flowId}/versions")).GetProperty("versions").EnumerateArray());
    }

    // A save without a name keeps the name.
    [Fact]
    public async Task Save_WithoutAName_KeepsTheName()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        FlowSeed.NodeSettings(definition, "source")["daysAhead"] = 90;

        // Act
        using var response = await FlowDefinitionEndpointsTests.SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Contoso mirror", (await FlowDefinitionEndpointsTests.GetFlowAsync(browser, flowId)).GetProperty("name").GetString());
    }

    // S-054, first criterion: the rules of create, the problem at the field "name" in the same shape.
    [Theory]
    [InlineData(61)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Rename_NameOf61CharactersOrEmptyOrBlank_IsRefusedAtItsFieldAndChangesNothing(int length)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        FlowSeed.NodeSettings(definition, "source")["daysAhead"] = 90;
        var name = length < 0 ? "   " : new string('a', length);

        // Act
        using var response = await SaveAsync(browser, flowId, definition, expectedVersion: 1, name);
        using var create = await FlowManagementSeed.CreateAsync(browser, name, Guid.NewGuid(), Guid.NewGuid());

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await FlowManagementSeed.JsonAsync(response)).GetProperty("errors");
        Assert.Equal(["name"], errors.EnumerateObject().Select(error => error.Name));
        var createErrors = (await FlowManagementSeed.JsonAsync(create)).GetProperty("errors");
        Assert.Equal(createErrors.GetProperty("name")[0].GetString(), errors.GetProperty("name")[0].GetString());
        var flow = await FlowDefinitionEndpointsTests.GetFlowAsync(browser, flowId);
        Assert.Equal(("Contoso mirror", 1), (flow.GetProperty("name").GetString(), flow.GetProperty("version").GetInt64()));
    }

    // The list, the flow and the connections' "Used by" show the new name at their next read.
    [Fact]
    public async Task Rename_Saved_IsShownByTheListAndTheConnectionsUsedBy()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);
        var flowId = await FlowManagementSeed.CreatedAsync(browser, "Contoso mirror", sourceId, targetId);
        var definition = JsonNode.Parse((await FlowDefinitionEndpointsTests.GetFlowAsync(browser, flowId)).GetProperty("definition").GetRawText())!.AsObject();

        // Act
        using var response = await SaveAsync(browser, flowId, definition, expectedVersion: 1, name: "Fabrikam mirror");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Fabrikam mirror", Assert.Single(await FlowManagementSeed.FlowsAsync(browser)).GetProperty("name").GetString());
        foreach (var connectionId in new[] { sourceId, targetId })
        {
            var usedBy = (await FlowManagementSeed.GetAsync(browser, $"/api/connections/{connectionId}")).GetProperty("usedBy");
            Assert.Equal("Fabrikam mirror", Assert.Single(usedBy.EnumerateArray()).GetProperty("name").GetString());
        }
    }

    // A flow being deleted is not renamed, as no other save of it is made.
    [Fact]
    public async Task Rename_FlowBeingDeleted_AnswersIllegalTransitionAndKeepsTheName()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        await FlowManagementSeed.ChangeFlowAsync(application, flowId, flow => flow.StartDeleting(Api.Flows.DeletionChoice.Remove));

        // Act
        using var response = await SaveAsync(browser, flowId, definition, expectedVersion: 1, name: "Fabrikam mirror");

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("illegalTransition", (await FlowManagementSeed.JsonAsync(response)).GetProperty("reason").GetString());
        Assert.Equal("Contoso mirror", (await FlowDefinitionEndpointsTests.GetFlowAsync(browser, flowId)).GetProperty("name").GetString());
    }

    // S-054, second criterion: one read model for the list and the flow.
    [Fact]
    public async Task Get_Flow_AnswersTheSameCountsLateLastChangeAndProgressAsItsEntryInTheList()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);
        var flowId = await FlowManagementSeed.CreatedAsync(browser, "Contoso mirror", sourceId, targetId);
        var other = await FlowManagementSeed.ConnectionsAsync(application, "Northwind Traders", "Northwind Traders target");
        await FlowManagementSeed.CreatedAsync(browser, "Northwind Traders mirror", other.SourceId, other.TargetId);
        var now = _clock.GetUtcNow().UtcDateTime;
        await FlowManagementSeed.LinkAsync(application, flowId, "unanswered-1", now.AddDays(1), MirrorMark.Unanswered);
        await FlowManagementSeed.LinkAsync(application, flowId, "accepted-1", now.AddDays(2), MirrorMark.None);
        await FlowManagementSeed.LinkAsync(application, flowId, "retired-1", now.AddDays(3), MirrorMark.None, retired: true);
        await FlowManagementSeed.LinkAsync(application, flowId, "beyond-window", now.AddDays(200), MirrorMark.Unanswered);
        await FlowManagementSeed.ChangeFlowAsync(application, flowId, flow =>
        {
            flow.Enable(now.AddMinutes(-20));
            flow.RecordRun(now.AddMinutes(-10), succeeded: true, now.AddMinutes(-8));
        });
        await RunWithAnAppliedItemAsync(application, flowId, now.AddMinutes(-10));
        var progress = application.Services.GetRequiredService<RunProgress>();
        Assert.True(progress.TryStart(flowId));
        progress.AddRead(flowId, 12);
        progress.SetTotal(flowId, 40);
        progress.AddApplied(flowId);

        // Act
        var flow = await FlowDefinitionEndpointsTests.GetFlowAsync(browser, flowId);
        var listed = (await FlowManagementSeed.FlowsAsync(browser)).Single(item => item.GetProperty("id").GetGuid() == flowId);
        progress.Finish(flowId);

        // Assert
        Assert.Equal((2, 1, 4), (flow.GetProperty("mirroredCount").GetInt32(), flow.GetProperty("unansweredCount").GetInt32(), flow.GetProperty("linkCount").GetInt32()));
        Assert.True(flow.GetProperty("late").GetBoolean());
        Assert.True(flow.GetProperty("running").GetBoolean());
        Assert.Equal((12, 1, 40), (flow.GetProperty("progress").GetProperty("read").GetInt32(), flow.GetProperty("progress").GetProperty("applied").GetInt32(), flow.GetProperty("progress").GetProperty("total").GetInt32()));
        Assert.Equal(now.AddMinutes(-10), flow.GetProperty("lastChangeAt").GetDateTime().ToUniversalTime());
        foreach (var property in listed.EnumerateObject())
        {
            Assert.True(flow.TryGetProperty(property.Name, out var value), $"GET /api/flows/{{id}} lacks {property.Name}.");
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(property.Value.GetRawText()), JsonNode.Parse(value.GetRawText())), $"{property.Name}: {property.Value} in the list, {value} for the flow.");
        }
    }

    // The same answer in every state of a flow, a removal that is under way and one that stopped included.
    [Theory]
    [InlineData("disabled", false)]
    [InlineData("active", false)]
    [InlineData("paused", false)]
    [InlineData("pausedDefinitionNotRunnable", false)]
    [InlineData("deleting", false)]
    [InlineData("deletionStuck", true)]
    public async Task Get_FlowInEveryState_AnswersEveryFieldOfItsEntryInTheList(string state, bool stuck)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);
        var flowId = await FlowManagementSeed.CreatedAsync(browser, "Contoso mirror", sourceId, targetId);
        var now = _clock.GetUtcNow().UtcDateTime;
        await FlowManagementSeed.LinkAsync(application, flowId, "accepted-1", now.AddDays(2), MirrorMark.None);
        await FlowManagementSeed.ChangeFlowAsync(application, flowId, flow =>
        {
            switch (state)
            {
                case "active":
                    flow.Enable(now);
                    break;
                case "paused":
                    flow.Enable(now);
                    flow.Pause(Api.Flows.PauseReason.GoogleQuota, now);
                    break;
                case "pausedDefinitionNotRunnable":
                    flow.Enable(now);
                    flow.Pause(Api.Flows.PauseReason.DefinitionNotRunnable, now);
                    break;
                case "deleting":
                    flow.StartDeleting(Api.Flows.DeletionChoice.Remove);
                    flow.DeletionDue(now.AddHours(1));
                    break;
                case "deletionStuck":
                    flow.StartDeleting(Api.Flows.DeletionChoice.Remove);
                    flow.DeletionStuck();
                    break;
            }
        });

        // Act
        var flow = await FlowDefinitionEndpointsTests.GetFlowAsync(browser, flowId);
        var listed = (await FlowManagementSeed.FlowsAsync(browser)).Single(item => item.GetProperty("id").GetGuid() == flowId);

        // Assert
        Assert.Equal((stuck, 1, true), (flow.GetProperty("deletionStuck").GetBoolean(), flow.GetProperty("linkCount").GetInt32(), flow.GetProperty("connectionsFixed").GetBoolean()));
        if (state == "pausedDefinitionNotRunnable")
        {
            Assert.Equal("definitionNotRunnable", flow.GetProperty("pauseReason").GetString());
        }
        foreach (var property in listed.EnumerateObject())
        {
            Assert.True(flow.TryGetProperty(property.Name, out var value), $"GET /api/flows/{{id}} lacks {property.Name}.");
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(property.Value.GetRawText()), JsonNode.Parse(value.GetRawText())), $"{property.Name}: {property.Value} in the list, {value} for the flow.");
        }
    }

    public static TheoryData<string, string> MirrorsAndChanges
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var mirror in new[] { "activeLink", "retiredLink", "retryItem", "runWithoutOutcome", "stopMarker" })
            {
                foreach (var change in new[] { "sourceConnection", "targetConnection", "targetCalendar" })
                {
                    data.Add(mirror, change);
                }
            }

            return data;
        }
    }

    // S-054, the decision of 2026-12-14: a flow with mirrors keeps its connections and its calendar, whatever it may
    // have written: a link, active or retired, a retry item, or a run that ended without an outcome.
    [Theory]
    [MemberData(nameof(MirrorsAndChanges))]
    public async Task Save_FlowWithMirrorsThatChangesAConnectionOrTheCalendar_AnswersConnectionsFixedAndStoresNothing(string mirror, string change)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        await MirrorAsync(application, flowId, mirror);
        await ChangeAsync(application, definition, change);

        // Act
        using var response = await SaveAsync(browser, flowId, definition, expectedVersion: 1, name: "Fabrikam mirror");

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await FlowManagementSeed.JsonAsync(response);
        Assert.Equal("connectionsFixed", problem.GetProperty("reason").GetString());
        Assert.Equal([change], problem.GetProperty("changed").EnumerateArray().Select(name => name.GetString()));
        var flow = await FlowDefinitionEndpointsTests.GetFlowAsync(browser, flowId);
        Assert.Equal(("Contoso mirror", 1, true), (flow.GetProperty("name").GetString(), flow.GetProperty("version").GetInt64(), flow.GetProperty("connectionsFixed").GetBoolean()));
    }

    // Disabling the flow first, or pausing it, frees nothing.
    [Theory]
    [InlineData("disabledAfterRunning")]
    [InlineData("active")]
    [InlineData("paused")]
    public async Task Save_FlowWithMirrorsInEveryState_AnswersConnectionsFixed(string state)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        await MirrorAsync(application, flowId, "activeLink");
        await FlowManagementSeed.ChangeFlowAsync(application, flowId, flow =>
        {
            flow.Enable(_clock.GetUtcNow().UtcDateTime);
            if (state == "paused")
            {
                flow.Pause(Api.Flows.PauseReason.GoogleQuota, _clock.GetUtcNow().UtcDateTime);
            }
            else if (state == "disabledAfterRunning")
            {
                flow.Disable();
            }
        });
        await ChangeAsync(application, definition, "targetConnection");

        // Act
        using var response = await FlowDefinitionEndpointsTests.SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("connectionsFixed", (await FlowManagementSeed.JsonAsync(response)).GetProperty("reason").GetString());
    }

    // A flow without mirrors can still be changed, even one whose runs ended without writing anything; and a flow with
    // mirrors still saves its other settings and its name.
    [Theory]
    [InlineData("none", "targetCalendar")]
    [InlineData("none", "sourceConnection")]
    [InlineData("finishedRunWithoutMirrors", "targetConnection")]
    [InlineData("activeLink", "otherSetting")]
    [InlineData("activeLink", "nothing")]
    public async Task Save_FlowWithoutMirrorsOrAChangeOfAnotherSetting_IsSaved(string mirror, string change)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        await MirrorAsync(application, flowId, mirror);
        await ChangeAsync(application, definition, change);
        var fixedBefore = (await FlowDefinitionEndpointsTests.GetFlowAsync(browser, flowId)).GetProperty("connectionsFixed").GetBoolean();

        // Act
        using var response = await SaveAsync(browser, flowId, definition, expectedVersion: 1, name: "Fabrikam mirror");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(mirror == "activeLink", fixedBefore);
        var flow = await FlowDefinitionEndpointsTests.GetFlowAsync(browser, flowId);
        Assert.Equal("Fabrikam mirror", flow.GetProperty("name").GetString());
        Assert.True(JsonNode.DeepEquals(definition, JsonNode.Parse(flow.GetProperty("definition").GetRawText())));
    }

    // A flow whose stored trigger or action is of a node type that is gone (paused because its definition cannot run,
    // S-046) can still be corrected with the same connections and calendar; its connections stay fixed.
    [Theory]
    [InlineData("microsoft365.calendar.changes", "nothing", HttpStatusCode.OK)]
    [InlineData("google.calendar.mirror", "nothing", HttpStatusCode.OK)]
    [InlineData("google.calendar.mirror", "targetConnection", HttpStatusCode.Conflict)]
    [InlineData("microsoft365.calendar.changes", "sourceConnection", HttpStatusCode.Conflict)]
    public async Task Save_StoredNodeTypeGone_CorrectsTheDefinitionButKeepsTheConnectionsFixed(string goneType, string change, HttpStatusCode expected)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        await MirrorAsync(application, flowId, "activeLink");
        await using (var scope = application.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<CretFlowDbContext>();
            var flow = await database.Flows.SingleAsync(candidate => candidate.Id == flowId, TestContext.Current.CancellationToken);
            var entry = database.Entry(flow).Property(candidate => candidate.DefinitionJson);
            entry.CurrentValue = entry.CurrentValue.Replace($"\"{goneType}\"", "\"retired.node.type\"", StringComparison.Ordinal);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await ChangeAsync(application, definition, change);

        // Act
        using var response = await FlowDefinitionEndpointsTests.SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.Conflict)
        {
            Assert.Equal([change], (await FlowManagementSeed.JsonAsync(response)).GetProperty("changed").EnumerateArray().Select(name => name.GetString()));
        }
    }

    // A run in progress may be writing its first mirror: a change of the connections waits for it to end. A save of
    // the other settings does not.
    [Fact]
    public async Task Save_ChangeOfAConnectionWhileARunIsInProgress_AnswersRunInProgressAndOtherSettingsAreSaved()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        var progress = application.Services.GetRequiredService<RunProgress>();
        Assert.True(progress.TryStart(flowId));
        var otherSetting = definition.DeepClone().AsObject();
        await ChangeAsync(application, otherSetting, "otherSetting");
        await ChangeAsync(application, definition, "targetConnection");

        // Act
        using var connection = await FlowDefinitionEndpointsTests.SaveAsync(browser, flowId, definition, expectedVersion: 1);
        using var setting = await FlowDefinitionEndpointsTests.SaveAsync(browser, flowId, otherSetting, expectedVersion: 1);
        var stillClaimed = progress.IsActive(flowId);
        progress.Finish(flowId);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, connection.StatusCode);
        Assert.Equal("runInProgress", (await FlowManagementSeed.JsonAsync(connection)).GetProperty("reason").GetString());
        Assert.Equal(HttpStatusCode.OK, setting.StatusCode);
        Assert.True(stillClaimed);
    }

    // The save that changes the connections holds the flow's claim while it checks and saves, and lets it go after.
    [Fact]
    public async Task Save_ChangeOfAConnection_ReleasesTheFlowsClaimWhateverItAnswers()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, targetId, definition) = await FlowSeed.MirrorAsync(application);
        var fixedDefinition = FlowSeed.Definition(await FlowSeed.Microsoft365Async(application, "Northwind Traders", Connectors.Microsoft365.Microsoft365Scopes.CalendarsReadBasic), targetId);
        var fixedId = await FlowSeed.FlowAsync(application, fixedDefinition, "Northwind Traders mirror");
        await MirrorAsync(application, fixedId, "activeLink");
        await ChangeAsync(application, definition, "targetConnection");
        fixedDefinition["nodes"]![2]!["connectionId"] = definition["nodes"]![2]!["connectionId"]!.DeepClone();
        var progress = application.Services.GetRequiredService<RunProgress>();

        // Act
        using var saved = await FlowDefinitionEndpointsTests.SaveAsync(browser, flowId, definition, expectedVersion: 1);
        using var refused = await FlowDefinitionEndpointsTests.SaveAsync(browser, fixedId, fixedDefinition, expectedVersion: 1);

        // Assert
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Conflict), (saved.StatusCode, refused.StatusCode));
        Assert.False(progress.IsActive(flowId));
        Assert.False(progress.IsActive(fixedId));
    }

    private static Task<HttpResponseMessage> SaveAsync(Browser browser, Guid flowId, JsonObject definition, long expectedVersion, string name) =>
        browser.SendAsync(HttpMethod.Put, $"/api/flows/{flowId}/definition", new { definition, expectedVersion, name });

    // What the flow may have written to its target, stored as the run would store it.
    private async Task MirrorAsync(CretFlowApplication application, Guid flowId, string mirror)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        switch (mirror)
        {
            case "none":
                return;
            case "activeLink":
                await FlowManagementSeed.LinkAsync(application, flowId, "event-1", now.AddDays(1), MirrorMark.None);
                return;
            case "retiredLink":
                await FlowManagementSeed.LinkAsync(application, flowId, "event-1", now.AddDays(1), MirrorMark.None, retired: true);
                return;
            case "stopMarker":
                // No method writes the marker yet (S-039); it is stored as that story will store it.
                await using (var markerScope = application.Services.CreateAsyncScope())
                {
                    var markerDatabase = markerScope.ServiceProvider.GetRequiredService<CretFlowDbContext>();
                    var flow = await markerDatabase.Flows.SingleAsync(candidate => candidate.Id == flowId, TestContext.Current.CancellationToken);
                    markerDatabase.Entry(flow).Property(candidate => candidate.MarkerEventId).CurrentValue = "marker-event-1";
                    await markerScope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
                }

                return;
        }

        await using var scope = application.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<CretFlowDbContext>();
        var run = Run.Start(Guid.NewGuid(), flowId, "Contoso mirror", 1, RunReason.Schedule, now);
        switch (mirror)
        {
            case "retryItem":
                database.RetryItems.Add(RetryItem.Create(Guid.NewGuid(), flowId, "event-1", RetryOperation.Upsert, "google.unavailable", now.AddDays(1), now));
                break;
            case "runWithoutOutcome":
                database.Runs.Add(run);
                break;
            case "finishedRunWithoutMirrors":
                run.Finish(RunReason.Schedule, note: null, RunOutcome.Succeeded, TimeSpan.FromSeconds(1), new RunCounts());
                database.Runs.Add(run);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mirror));
        }

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    // The definition with one change: another connection of the same provider, another calendar, or another setting.
    private static async Task ChangeAsync(CretFlowApplication application, JsonObject definition, string change)
    {
        switch (change)
        {
            case "nothing":
                return;
            case "sourceConnection":
                definition["nodes"]![0]!["connectionId"] = await FlowSeed.Microsoft365Async(application, "Northwind Traders", Connectors.Microsoft365.Microsoft365Scopes.CalendarsReadBasic);
                return;
            case "targetConnection":
                definition["nodes"]![2]!["connectionId"] = await FlowSeed.GoogleAsync(application, "Northwind Traders target");
                return;
            case "targetCalendar":
                FlowSeed.NodeSettings(definition, "target")["calendarId"] = "synthetic-calendar-2";
                FlowSeed.NodeSettings(definition, "target")["calendarName"] = "Fabrikam";
                return;
            case "otherSetting":
                FlowSeed.NodeSettings(definition, "source")["daysAhead"] = 90;
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(change));
        }
    }

    // A run that applied one item at the given time, which the flow's last change reads.
    private static async Task RunWithAnAppliedItemAsync(CretFlowApplication application, Guid flowId, DateTime at)
    {
        await using var scope = application.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<CretFlowDbContext>();
        var run = Run.Start(Guid.NewGuid(), flowId, "Contoso mirror", 1, RunReason.Schedule, at);
        run.Finish(RunReason.Schedule, note: null, RunOutcome.Succeeded, TimeSpan.FromSeconds(1), new RunCounts());
        database.Runs.Add(run);
        database.RunItems.Add(new RunItem(Guid.NewGuid(), run.Id, 0, at, RunItemAction.Created, linkId: null, "target", "source-key-hash"));
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private CretFlowApplication Application() => new CretFlowApplication(_directory).WithSyntheticProfiles().WithTimeProvider(_clock);
}

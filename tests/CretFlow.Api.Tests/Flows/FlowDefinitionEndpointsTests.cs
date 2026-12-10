using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Connectors.Microsoft365;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Flows;

// Reading a flow, saving its definition and listing its earlier versions (REQ-016, REQ-020, REQ-007).
public sealed class FlowDefinitionEndpointsTests : IDisposable
{
    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Get_StoredFlow_AnswersItsDefinitionVersionAndState()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, sourceId, _, definition) = await FlowSeed.MirrorAsync(application);

        // Act
        var flow = await GetFlowAsync(browser, flowId);

        // Assert
        Assert.Equal("Contoso mirror", flow.GetProperty("name").GetString());
        Assert.Equal("disabled", flow.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, flow.GetProperty("pauseReason").ValueKind);
        Assert.Equal(1, flow.GetProperty("version").GetInt64());
        Assert.Equal(sourceId, flow.GetProperty("definition").GetProperty("nodes")[0].GetProperty("connectionId").GetGuid());
        Assert.True(JsonNode.DeepEquals(definition, JsonNode.Parse(flow.GetProperty("definition").GetRawText())));
    }

    [Fact]
    public async Task Get_UnknownFlow_AnswersNotFound()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        var status = await browser.StatusAsync(HttpMethod.Get, $"/api/flows/{Guid.NewGuid()}");

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    public static TheoryData<string, string, string> SingleIssues => new()
    {
        { "unknownType", "definition.nodes[1].type", FlowDefinitionProblemCodes.UnknownType },
        { "branch", "definition.nodes[0]", FlowDefinitionProblemCodes.Branch },
        { "cycle", "definition.edges", FlowDefinitionProblemCodes.Cycle },
        { "noConnection", "definition.nodes[0].connectionId", FlowDefinitionProblemCodes.ConnectionRequired },
        { "unknownConnection", "definition.nodes[2].connectionId", FlowDefinitionProblemCodes.UnknownConnection },
        { "wrongProvider", "definition.nodes[2].connectionId", FlowDefinitionProblemCodes.WrongProvider },
        { "duplicateNodeId", "definition.nodes[1].id", FlowDefinitionProblemCodes.DuplicateNodeId },
    };

    // REQ-016, first scenario: one problem per issue, and the stored version is unchanged.
    [Theory]
    [MemberData(nameof(SingleIssues))]
    public async Task SaveDefinition_OneIssue_AnswersBadRequestWithOneProblemAndKeepsTheVersion(string issue, string field, string code)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, sourceId, _, definition) = await FlowSeed.MirrorAsync(application);
        Break(definition, issue, sourceId);

        // Act
        using var response = await SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        var problems = await ProblemsAsync(response);
        var problem = Assert.Single(problems);
        Assert.Equal((field, code), (problem.Field, problem.Code));
        await AssertUnchangedAsync(browser, flowId);
    }

    [Fact]
    public async Task SaveDefinition_UnknownTypeBranchCycleAndNodeWithoutConnection_AnswersOneProblemPerIssue()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, sourceId, _, definition) = await FlowSeed.MirrorAsync(application);
        Break(definition, "unknownType", sourceId);
        Break(definition, "noConnectionOnTheAction", sourceId);
        definition["edges"] = new JsonArray
        {
            new JsonObject { ["from"] = "source", ["to"] = "shape" },
            new JsonObject { ["from"] = "source", ["to"] = "target" },
            new JsonObject { ["from"] = "shape", ["to"] = "source" },
        };

        // Act
        using var response = await SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        var problems = await ProblemsAsync(response);
        Assert.Equal(
            [FlowDefinitionProblemCodes.Branch, FlowDefinitionProblemCodes.ConnectionRequired, FlowDefinitionProblemCodes.Cycle, FlowDefinitionProblemCodes.UnknownType],
            problems.Select(problem => problem.Code).Order(StringComparer.Ordinal));
        await AssertUnchangedAsync(browser, flowId);
    }

    // REQ-016, second scenario: the window is days back and days ahead, so an end before the start is a negative
    // daysBack or a daysAhead of 0.
    [Theory]
    [InlineData("daysBack", -1)]
    [InlineData("daysAhead", 0)]
    [InlineData("intervalMinutes", 0)]
    public async Task SaveDefinition_WindowEndBeforeStartOrIntervalUnderOneMinute_IsRefusedNamingTheField(string setting, int value)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        FlowSeed.NodeSettings(definition, "source")[setting] = value;

        // Act
        using var response = await SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        var problem = Assert.Single(await ProblemsAsync(response));
        Assert.Equal(($"definition.nodes[0].settings.{setting}", "outOfRange", "source"), (problem.Field, problem.Code, problem.NodeId));
        await AssertUnchangedAsync(browser, flowId);
    }

    // REQ-020, third scenario.
    [Fact]
    public async Task SaveDefinition_FourHundredDaysAhead_IsRefusedWithTheAllowedRange()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        FlowSeed.NodeSettings(definition, "source")["daysAhead"] = 400;

        // Act
        using var response = await SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        var problem = Assert.Single(await ProblemsAsync(response));
        Assert.Equal("definition.nodes[0].settings.daysAhead", problem.Field);
        Assert.Contains("1 to 365", problem.Message, StringComparison.Ordinal);
        await AssertUnchangedAsync(browser, flowId);
    }

    [Fact]
    public async Task SaveDefinition_GuardAndMarkOutOfRange_NamesBothFields()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        definition["settings"]!["guard"]!["percent"] = 101;
        FlowSeed.NodeSettings(definition, "shape")["marks"]!["unanswered"] = "[?]\n";

        // Act
        using var response = await SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        var problems = await ProblemsAsync(response);
        Assert.Equal(
            [("definition.nodes[1].settings.marks.unanswered", "lineBreak"), ("definition.settings.guard.percent", "outOfRange")],
            problems.Select(problem => (problem.Field, problem.Code)).Order());
    }

    // The settings readers of the run take what validation passed; a number they cannot read as an int is refused here
    // rather than stored.
    [Theory]
    [InlineData("source", "daysAhead", "120.0", "definition.nodes[0].settings.daysAhead")]
    [InlineData("target", "markerDelayMinutes", "3e1", "definition.nodes[2].settings.markerDelayMinutes")]
    [InlineData(null, "minimum", "20.0", "definition.settings.guard.minimum")]
    public async Task SaveDefinition_WholeNumberWrittenWithAFractionOrAnExponent_IsRefusedAsTheWrongType(string? nodeId, string setting, string json, string field)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        var settings = nodeId is null ? definition["settings"]!["guard"]!.AsObject() : FlowSeed.NodeSettings(definition, nodeId);
        settings[setting] = JsonNode.Parse(json);

        // Act
        using var response = await SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        var problem = Assert.Single(await ProblemsAsync(response));
        Assert.Equal((field, "wrongType"), (problem.Field, problem.Code));
        await AssertUnchangedAsync(browser, flowId);
    }

    // A lone surrogate escaped in the JSON text is no text: a problem of its field, not an error of the server.
    [Fact]
    public async Task SaveDefinition_MarkWithALoneSurrogate_IsRefusedNamingTheField()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        FlowSeed.NodeSettings(definition, "shape")["marks"]!["unanswered"] = "lone-surrogate";
        var body = new JsonObject { ["definition"] = definition, ["expectedVersion"] = 1 }.ToJsonString().Replace("lone-surrogate", "[?\\ud800]", StringComparison.Ordinal);
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri($"/api/flows/{flowId}/definition", UriKind.Relative))
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };

        // Act
        using var response = await browser.Client.SendAsync(request, TestContext.Current.CancellationToken);

        // Assert
        var problem = Assert.Single(await ProblemsAsync(response));
        Assert.Equal(("definition.nodes[1].settings.marks.unanswered", "wrongType"), (problem.Field, problem.Code));
        await AssertUnchangedAsync(browser, flowId);
    }

    // REQ-016, third scenario: the version rises by one and the earlier one is kept.
    [Fact]
    public async Task SaveDefinition_ValidChange_RaisesTheVersionByOneAndKeepsTheEarlierOne()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        var first = definition.DeepClone();
        FlowSeed.NodeSettings(definition, "source")["daysAhead"] = 90;

        // Act
        using var response = await SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("version").GetInt64());
        var flow = await GetFlowAsync(browser, flowId);
        Assert.Equal(2, flow.GetProperty("version").GetInt64());
        Assert.Equal(90, flow.GetProperty("definition").GetProperty("nodes")[0].GetProperty("settings").GetProperty("daysAhead").GetInt32());
        var earlier = Assert.Single((await VersionsAsync(browser, flowId)).EnumerateArray());
        Assert.Equal(1, earlier.GetProperty("version").GetInt64());
        Assert.Equal(FlowSeed.CreatedAt, earlier.GetProperty("savedAt").GetDateTime().ToUniversalTime());
        Assert.True(JsonNode.DeepEquals(first, JsonNode.Parse(earlier.GetProperty("definition").GetRawText())));
    }

    // REQ-016, fourth scenario.
    [Fact]
    public async Task SaveDefinition_OnlyPositionsMoved_KeepsTheVersionAndStoresThePositions()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        definition["nodes"]![2]!["position"]!["y"] = 160;

        // Act
        using var response = await SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var flow = await GetFlowAsync(browser, flowId);
        Assert.Equal(1, flow.GetProperty("version").GetInt64());
        Assert.Equal(160, flow.GetProperty("definition").GetProperty("nodes")[2].GetProperty("position").GetProperty("y").GetDouble());
        Assert.Empty((await VersionsAsync(browser, flowId)).EnumerateArray());
    }

    // REQ-007, second scenario, the save half.
    [Fact]
    public async Task SaveDefinition_FullDetailOnAConnectionWithOnlyReadBasic_AnswersReauthorizationRequiredAndKeepsTheDefinition()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, sourceId, _, definition) = await FlowSeed.MirrorAsync(application, Microsoft365Scopes.CalendarsReadBasic);
        var before = await GetFlowAsync(browser, flowId);
        FlowSeed.NodeSettings(definition, "shape")["detailLevel"] = "full";

        // Act
        using var response = await SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("reauthorizationRequired", problem.GetProperty("reason").GetString());
        Assert.Equal(sourceId, problem.GetProperty("connectionId").GetGuid());
        var scope = Assert.Single(problem.GetProperty("scopes").EnumerateArray()).GetString()!;
        Assert.Equal("Calendars.Read", Microsoft365Scopes.ShortName(scope));
        var after = await GetFlowAsync(browser, flowId);
        Assert.Equal(before.GetRawText(), after.GetRawText());
        Assert.Empty((await VersionsAsync(browser, flowId)).EnumerateArray());
    }

    [Theory]
    [InlineData("titleTimeLocation", Microsoft365Scopes.CalendarsRead)]
    [InlineData("busyOnly", Microsoft365Scopes.CalendarsReadBasic)]
    [InlineData("full", Microsoft365Scopes.CalendarsRead)]
    [InlineData("full", "Calendars.Read")]
    public async Task SaveDefinition_DetailLevelThatTheConnectionsScopesAllow_IsSaved(string detailLevel, string grantedScope)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application, grantedScope);
        FlowSeed.NodeSettings(definition, "shape")["detailLevel"] = detailLevel;
        FlowSeed.NodeSettings(definition, "source")["daysBack"] = 0;

        // Act
        var status = await browser.StatusAsync(HttpMethod.Put, $"/api/flows/{flowId}/definition", new { definition, expectedVersion = 1 });

        // Assert
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(2, (await GetFlowAsync(browser, flowId)).GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task SaveDefinition_ConnectionWithoutAnyCalendarScope_AnswersReauthorizationRequiredForReadBasic()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application, Microsoft365Scopes.Profile);
        FlowSeed.NodeSettings(definition, "source")["daysBack"] = 0;

        // Act
        using var response = await SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(Microsoft365Scopes.CalendarsReadBasic, Assert.Single(problem.GetProperty("scopes").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task SaveDefinition_ExpectedVersionNotTheStoredOne_AnswersVersionChanged()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        FlowSeed.NodeSettings(definition, "source")["daysAhead"] = 90;
        Assert.Equal(HttpStatusCode.OK, await browser.StatusAsync(HttpMethod.Put, $"/api/flows/{flowId}/definition", new { definition, expectedVersion = 1 }));
        FlowSeed.NodeSettings(definition, "source")["daysAhead"] = 60;

        // Act
        using var response = await SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(("versionChanged", 2L), (problem.GetProperty("reason").GetString(), problem.GetProperty("version").GetInt64()));
        Assert.Equal(90, (await GetFlowAsync(browser, flowId)).GetProperty("definition").GetProperty("nodes")[0].GetProperty("settings").GetProperty("daysAhead").GetInt32());
    }

    [Fact]
    public async Task SaveDefinition_FlowBeingDeleted_AnswersIllegalTransition()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        await ChangeFlowAsync(application, flowId, flow => flow.StartDeleting(DeletionChoice.Remove));
        FlowSeed.NodeSettings(definition, "source")["daysAhead"] = 90;

        // Act
        using var response = await SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(("illegalTransition", "deleting", "saveDefinition"), (problem.GetProperty("reason").GetString(), problem.GetProperty("state").GetString(), problem.GetProperty("transition").GetString()));
        await AssertUnchangedAsync(browser, flowId);
    }

    [Fact]
    public async Task SaveDefinition_RequestWithoutDefinitionOrVersion_AnswersBadRequestNamingTheFields()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, _) = await FlowSeed.MirrorAsync(application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Put, $"/api/flows/{flowId}/definition", new { });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("definition", out _));
        Assert.True(errors.TryGetProperty("expectedVersion", out _));
    }

    // The request's shape is refused before the definition is built from it, also for an empty node or edge.
    [Theory]
    [InlineData("nodes")]
    [InlineData("edges")]
    public async Task SaveDefinition_NullNodeOrEdge_AnswersBadRequestAndKeepsTheVersion(string list)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        definition[list]!.AsArray().Add(null);

        // Act
        using var response = await SaveAsync(browser, flowId, definition, expectedVersion: 1);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertUnchangedAsync(browser, flowId);
    }

    // The flows group reads at most FlowRoutes.MaximumRequestBodySize bytes of a body; a definition is a few kilobytes.
    // Sent with its length, the body is refused before it is read; sent without one (chunked), while it is read.
    [Theory]
    [InlineData(200 * 1024, true, HttpStatusCode.BadRequest)]
    [InlineData(200 * 1024, false, HttpStatusCode.BadRequest)]
    [InlineData(300 * 1024, true, HttpStatusCode.RequestEntityTooLarge)]
    [InlineData(300 * 1024, false, HttpStatusCode.RequestEntityTooLarge)]
    public async Task SaveDefinition_BodyOfTheGivenSize_IsReadOnlyUpToTheLimit(int padding, bool withLength, HttpStatusCode expected)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (flowId, _, _, definition) = await FlowSeed.MirrorAsync(application);
        FlowSeed.NodeSettings(definition, "source")["padding"] = new string('x', padding);
        var body = new JsonObject { ["definition"] = definition, ["expectedVersion"] = 1 }.ToJsonString();
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri($"/api/flows/{flowId}/definition", UriKind.Relative))
        {
            Content = withLength
                ? new StringContent(body, System.Text.Encoding.UTF8, "application/json")
                : new StreamContent(new UnknownLengthStream(System.Text.Encoding.UTF8.GetBytes(body))) { Headers = { { "Content-Type", "application/json" } } },
        };

        // Act
        using var response = await browser.Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(withLength, request.Content.Headers.ContentLength is not null);

        // Assert
        Assert.Equal(expected, response.StatusCode);
        await AssertUnchangedAsync(browser, flowId);
    }

    [Fact]
    public async Task Versions_UnknownFlow_AnswersNotFound()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        var status = await browser.StatusAsync(HttpMethod.Get, $"/api/flows/{Guid.NewGuid()}/versions");

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    internal static async Task<JsonElement> GetFlowAsync(Browser browser, Guid flowId)
    {
        using var response = await browser.SendAsync(HttpMethod.Get, $"/api/flows/{flowId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
    }

    internal static Task<HttpResponseMessage> SaveAsync(Browser browser, Guid flowId, JsonObject definition, long expectedVersion) =>
        browser.SendAsync(HttpMethod.Put, $"/api/flows/{flowId}/definition", new { definition, expectedVersion });

    internal static async Task ChangeFlowAsync(CretFlowApplication application, Guid flowId, Action<Flow> change)
    {
        await using var scope = application.Services.CreateAsyncScope();
        var flow = await scope.ServiceProvider.GetRequiredService<IFlowRepository>().FindAsync(flowId, TestContext.Current.CancellationToken);
        change(flow!);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<JsonElement> VersionsAsync(Browser browser, Guid flowId)
    {
        using var response = await browser.SendAsync(HttpMethod.Get, $"/api/flows/{flowId}/versions");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("versions");
    }

    private static async Task<List<(string Field, string Code, string Message, string? NodeId)>> ProblemsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var problems = body.GetProperty("problems").EnumerateArray()
            .Select(problem => (
                problem.GetProperty("field").GetString()!,
                problem.GetProperty("code").GetString()!,
                problem.GetProperty("message").GetString()!,
                problem.GetProperty("nodeId").GetString()))
            .ToList();
        var errors = body.GetProperty("errors");
        Assert.All(problems, problem => Assert.Contains(problem.Item3, errors.GetProperty(problem.Item1).EnumerateArray().Select(message => message.GetString())));
        return problems;
    }

    private static async Task AssertUnchangedAsync(Browser browser, Guid flowId)
    {
        var flow = await GetFlowAsync(browser, flowId);
        Assert.Equal(1, flow.GetProperty("version").GetInt64());
        Assert.Equal(120, flow.GetProperty("definition").GetProperty("nodes")[0].GetProperty("settings").GetProperty("daysAhead").GetInt32());
        Assert.Empty((await VersionsAsync(browser, flowId)).EnumerateArray());
    }

    private static void Break(JsonObject definition, string issue, Guid sourceId)
    {
        var nodes = definition["nodes"]!.AsArray();
        switch (issue)
        {
            case "unknownType":
                nodes[1]!["type"] = "contoso.unknown";
                break;
            case "branch":
                definition["edges"]!.AsArray().Add(new JsonObject { ["from"] = "source", ["to"] = "target" });
                definition["edges"]!.AsArray().RemoveAt(1);
                break;
            case "cycle":
                definition["edges"]!.AsArray().Add(new JsonObject { ["from"] = "target", ["to"] = "source" });
                break;
            case "noConnection":
                nodes[0]!["connectionId"] = null;
                break;
            case "noConnectionOnTheAction":
                nodes[2]!["connectionId"] = null;
                break;
            case "unknownConnection":
                nodes[2]!["connectionId"] = Guid.NewGuid();
                break;
            case "wrongProvider":
                nodes[2]!["connectionId"] = sourceId;
                break;
            case "duplicateNodeId":
                nodes[1]!["id"] = "source";
                definition["edges"] = new JsonArray { new JsonObject { ["from"] = "source", ["to"] = "target" } };
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(issue));
        }
    }

    private CretFlowApplication Application() => new CretFlowApplication(_directory).WithSyntheticProfiles();

    // A body whose length the client does not know, so it is sent without Content-Length.
    private sealed class UnknownLengthStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}

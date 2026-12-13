using System.Net;
using System.Text.Json;
using CretFlow.Connectors.Microsoft365;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests.Flows;

// The calendar mirror template and creating a flow from it (REQ-015, the API half; REQ-007 on creation).
public sealed class FlowTemplateEndpointsTests : IDisposable
{
    private static readonly string[] MirrorNodeTypes = ["microsoft365.calendar.changes", "calendar.shape", "google.calendar.mirror"];

    private readonly TestDirectory _directory = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Templates_SignedIn_AnswerTheCalendarMirrorWithItsThreeNodeTypesAndTheCurrentDefaults()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        var answer = await FlowManagementSeed.GetAsync(browser, "/api/flow-templates");

        // Assert
        var template = Assert.Single(answer.GetProperty("templates").EnumerateArray());
        Assert.Equal(FlowManagementSeed.TemplateKey, template.GetProperty("key").GetString());
        Assert.Equal("Mirror a Microsoft 365 calendar to Google", template.GetProperty("name").GetString());
        Assert.Equal(MirrorNodeTypes, template.GetProperty("nodeTypes").EnumerateArray().Select(type => type.GetString()));
        var defaults = template.GetProperty("defaults");
        Assert.Equal(7, defaults.GetProperty("daysBack").GetInt32());
        Assert.Equal(120, defaults.GetProperty("daysAhead").GetInt32());
        Assert.Equal(2, defaults.GetProperty("intervalMinutes").GetInt32());
        Assert.Equal("titleTimeLocation", defaults.GetProperty("detailLevel").GetString());
        Assert.Equal("[?]", defaults.GetProperty("marks").GetProperty("unanswered").GetString());
        Assert.Equal("none", defaults.GetProperty("reminders").GetString());
        Assert.Equal(25, defaults.GetProperty("guard").GetProperty("percent").GetInt32());
        Assert.False(defaults.TryGetProperty("titleRetentionDays", out _));
        Assert.False(defaults.TryGetProperty("calendarId", out _));
    }

    // REQ-015, first scenario, the API half.
    [Fact]
    public async Task Create_ConnectedSourceAndTargetWithACalendar_StoresADisabledFlowOfTheThreeNodesWithTheDefaults()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);
        var defaults = (await FlowManagementSeed.GetAsync(browser, "/api/flow-templates")).GetProperty("templates")[0].GetProperty("defaults");

        // Act
        using var response = await FlowManagementSeed.CreateAsync(browser, "Contoso mirror", sourceId, targetId);

        // Assert
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await FlowManagementSeed.JsonAsync(response);
        var flowId = created.GetProperty("id").GetGuid();
        Assert.Equal($"/api/flows/{flowId}", response.Headers.Location?.OriginalString);
        var flow = await FlowManagementSeed.GetAsync(browser, $"/api/flows/{flowId}");
        Assert.Equal("Contoso mirror", flow.GetProperty("name").GetString());
        Assert.Equal("disabled", flow.GetProperty("state").GetString());
        Assert.Equal(1, flow.GetProperty("version").GetInt64());
        var definition = flow.GetProperty("definition");
        var nodes = definition.GetProperty("nodes").EnumerateArray().ToList();
        Assert.Equal(MirrorNodeTypes, nodes.Select(node => node.GetProperty("type").GetString()));
        var edges = definition.GetProperty("edges").EnumerateArray().Select(edge => (edge.GetProperty("from").GetString(), edge.GetProperty("to").GetString())).ToList();
        Assert.Equal([(nodes[0].GetProperty("id").GetString(), nodes[1].GetProperty("id").GetString()), (nodes[1].GetProperty("id").GetString(), nodes[2].GetProperty("id").GetString())], edges);
        Assert.Equal(sourceId, nodes[0].GetProperty("connectionId").GetGuid());
        Assert.Equal(JsonValueKind.Null, nodes[1].GetProperty("connectionId").ValueKind);
        Assert.Equal(targetId, nodes[2].GetProperty("connectionId").GetGuid());
        var trigger = nodes[0].GetProperty("settings");
        Assert.Equal((7, 120, 2), (trigger.GetProperty("daysBack").GetInt32(), trigger.GetProperty("daysAhead").GetInt32(), trigger.GetProperty("intervalMinutes").GetInt32()));
        var shape = nodes[1].GetProperty("settings");
        foreach (var name in new[] { "detailLevel", "marks", "mirrorDeclined", "privateAppointments" })
        {
            Assert.True(JsonElement.DeepEquals(defaults.GetProperty(name), shape.GetProperty(name)), name);
        }

        var action = nodes[2].GetProperty("settings");
        Assert.Equal(FlowManagementSeed.TargetCalendarId, action.GetProperty("calendarId").GetString());
        Assert.Equal(FlowManagementSeed.TargetCalendarName, action.GetProperty("calendarName").GetString());
        Assert.Equal(("none", true, 30), (action.GetProperty("reminders").GetString(), action.GetProperty("markerEnabled").GetBoolean(), action.GetProperty("markerDelayMinutes").GetInt32()));
        Assert.True(JsonElement.DeepEquals(defaults.GetProperty("guard"), definition.GetProperty("settings").GetProperty("guard")));
    }

    [Fact]
    public async Task Create_WithOverrides_StoresTheOverriddenSettingsAndTheDefaultsForTheRest()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);

        // Act
        var flowId = await FlowManagementSeed.CreatedAsync(browser, "Contoso mirror", sourceId, targetId, new
        {
            daysAhead = 60,
            marks = new { unanswered = "(?)" },
            reminders = "calendarDefault",
            guard = new { minimum = 5 },
        });

        // Assert
        var flow = await FlowManagementSeed.GetAsync(browser, $"/api/flows/{flowId}");
        var trigger = FlowManagementSeed.NodeSettings(flow, "microsoft365.calendar.changes");
        Assert.Equal((7, 60), (trigger.GetProperty("daysBack").GetInt32(), trigger.GetProperty("daysAhead").GetInt32()));
        var marks = FlowManagementSeed.NodeSettings(flow, "calendar.shape").GetProperty("marks");
        Assert.Equal(("(?)", "[~]"), (marks.GetProperty("unanswered").GetString(), marks.GetProperty("tentative").GetString()));
        Assert.Equal("calendarDefault", FlowManagementSeed.NodeSettings(flow, "google.calendar.mirror").GetProperty("reminders").GetString());
        var guard = flow.GetProperty("definition").GetProperty("settings").GetProperty("guard");
        Assert.Equal((5, 25), (guard.GetProperty("minimum").GetInt32(), guard.GetProperty("percent").GetInt32()));
    }

    // REQ-015, second scenario, the API half.
    [Fact]
    public async Task Create_SecondFlowOnTheSameMicrosoft365Connection_IsRefusedNamingTheFlowThatUsesIt()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);
        var otherTargetId = await FlowManagementSeed.GoogleWithTargetAsync(application, "Northwind Traders");
        var firstId = await FlowManagementSeed.CreatedAsync(browser, "Contoso mirror", sourceId, targetId);

        // Act
        using var response = await FlowManagementSeed.CreateAsync(browser, "Second mirror", sourceId, otherTargetId);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await FlowManagementSeed.JsonAsync(response);
        Assert.Equal("sourceInUse", problem.GetProperty("reason").GetString());
        Assert.Equal(firstId, problem.GetProperty("flowId").GetGuid());
        Assert.Equal("Contoso mirror", problem.GetProperty("flowName").GetString());
        Assert.Single(await FlowManagementSeed.FlowsAsync(browser));
    }

    // REQ-015, third scenario, the API half: the source or the target.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Create_ConnectionInReauthorizationRequired_IsRefusedWithItsId(bool source)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);
        var setAside = source ? sourceId : targetId;
        await FlowManagementSeed.RequireReauthorizationAsync(application, setAside);

        // Act
        using var response = await FlowManagementSeed.CreateAsync(browser, "Contoso mirror", sourceId, targetId);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await FlowManagementSeed.JsonAsync(response);
        Assert.Equal("connectionNeedsReauthorization", problem.GetProperty("reason").GetString());
        Assert.Equal(setAside, problem.GetProperty("connectionId").GetGuid());
        Assert.Empty(await FlowManagementSeed.FlowsAsync(browser));
    }

    [Fact]
    public async Task Create_GoogleConnectionWithoutATargetCalendar_IsRefused()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var sourceId = await FlowSeed.Microsoft365Async(application, "Contoso", Microsoft365Scopes.CalendarsReadBasic);
        var targetId = await FlowSeed.GoogleAsync(application, "Fabrikam");

        // Act
        using var response = await FlowManagementSeed.CreateAsync(browser, "Contoso mirror", sourceId, targetId);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await FlowManagementSeed.JsonAsync(response);
        Assert.Equal("noTargetCalendar", problem.GetProperty("reason").GetString());
        Assert.Equal(targetId, problem.GetProperty("connectionId").GetGuid());
        Assert.Empty(await FlowManagementSeed.FlowsAsync(browser));
    }

    // REQ-007 on creation: the scope check of the saved definition applies to a new flow too.
    [Fact]
    public async Task Create_FullDetailOnAConnectionWithOnlyReadBasic_IsRefusedNamingCalendarsRead()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);

        // Act
        using var response = await FlowManagementSeed.CreateAsync(browser, "Contoso mirror", sourceId, targetId, new { detailLevel = "full" });

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await FlowManagementSeed.JsonAsync(response);
        Assert.Equal("reauthorizationRequired", problem.GetProperty("reason").GetString());
        Assert.Equal(sourceId, problem.GetProperty("connectionId").GetGuid());
        Assert.Equal("Calendars.Read", Microsoft365Scopes.ShortName(Assert.Single(problem.GetProperty("scopes").EnumerateArray()).GetString()!));
        Assert.Empty(await FlowManagementSeed.FlowsAsync(browser));
    }

    [Theory]
    [InlineData("daysAhead", 400, "settings.daysAhead", "outOfRange")]
    [InlineData("intervalMinutes", 0, "settings.intervalMinutes", "outOfRange")]
    [InlineData("detailLevel", "everything", "settings.detailLevel", "notAllowed")]
    [InlineData("calendarId", "another-calendar", "settings.calendarId", "unknown")]
    public async Task Create_OverrideThatIsNotAllowed_IsRefusedNamingTheSettingsField(string name, object value, string field, string code)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);

        // Act
        using var response = await FlowManagementSeed.CreateAsync(browser, "Contoso mirror", sourceId, targetId, new Dictionary<string, object> { [name] = value });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await FlowManagementSeed.JsonAsync(response);
        var only = Assert.Single(problem.GetProperty("problems").EnumerateArray());
        Assert.Equal((field, code), (only.GetProperty("field").GetString(), only.GetProperty("code").GetString()));
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _));
        Assert.Empty(await FlowManagementSeed.FlowsAsync(browser));
    }

    [Fact]
    public async Task Create_RequestWithoutItsParts_IsRefusedNamingEachField()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, "/api/flows", new { template = "somethingElse", name = " " });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await FlowManagementSeed.JsonAsync(response)).GetProperty("errors");
        foreach (var field in new[] { "template", "name", "sourceConnectionId", "targetConnectionId" })
        {
            Assert.True(errors.TryGetProperty(field, out _), field);
        }
    }

    [Fact]
    public async Task Create_ConnectionsOfTheWrongProviderOrUnknown_IsRefusedNamingEachField()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (sourceId, _) = await FlowManagementSeed.ConnectionsAsync(application);

        // Act
        using var response = await FlowManagementSeed.CreateAsync(browser, "Contoso mirror", Guid.NewGuid(), sourceId);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = (await FlowManagementSeed.JsonAsync(response)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("sourceConnectionId", out _));
        Assert.True(errors.TryGetProperty("targetConnectionId", out _));
    }

    private CretFlowApplication Application() => new CretFlowApplication(_directory).WithSyntheticProfiles().WithTimeProvider(_clock);
}

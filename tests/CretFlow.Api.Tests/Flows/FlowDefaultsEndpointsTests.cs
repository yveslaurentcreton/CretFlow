using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CretFlow.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests.Flows;

// The defaults a new flow starts from and the title retention, set through the API (REQ-015, REQ-059).
public sealed class FlowDefaultsEndpointsTests : IDisposable
{
    private const string Path = "/api/settings/flow-defaults";

    private readonly TestDirectory _directory = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Get_InitialDefaults_AnswersEveryDefaultAndTheTitleRetention()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        var defaults = await FlowManagementSeed.GetAsync(browser, Path);

        // Assert
        var expected = JsonNode.Parse("""
            {
              "daysBack": 7, "daysAhead": 120, "intervalMinutes": 2,
              "detailLevel": "titleTimeLocation", "marks": { "unanswered": "[?]", "tentative": "[~]", "declined": "[x]" },
              "mirrorDeclined": false, "privateAppointments": "mask",
              "reminders": "none", "markerEnabled": true, "markerDelayMinutes": 30,
              "guard": { "minimum": 20, "percent": 25 },
              "titleRetentionDays": 30
            }
            """);
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(defaults.GetRawText())), defaults.GetRawText());
    }

    // A retention of 0 is stored, and a flow created afterwards starts from the new defaults; an existing flow keeps
    // its own settings.
    [Fact]
    public async Task Put_TitleRetentionOfZeroAndOtherDefaults_IsStoredAndAFlowCreatedAfterwardsStartsFromThem()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);
        var (otherSourceId, otherTargetId) = await FlowManagementSeed.ConnectionsAsync(application, "Northwind Traders", "Northwind Traders target");
        var earlierId = await FlowManagementSeed.CreatedAsync(browser, "Earlier mirror", otherSourceId, otherTargetId);
        var changed = JsonNode.Parse((await FlowManagementSeed.GetAsync(browser, Path)).GetRawText())!.AsObject();
        changed["daysAhead"] = 60;
        changed["detailLevel"] = "busyOnly";
        changed["marks"]!["unanswered"] = "(?)";
        changed["markerDelayMinutes"] = 45;
        changed["guard"]!["percent"] = 40;
        changed["titleRetentionDays"] = 0;

        // Act
        using var response = await browser.SendAsync(HttpMethod.Put, Path, changed);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(JsonNode.DeepEquals(changed, JsonNode.Parse((await FlowManagementSeed.JsonAsync(response)).GetRawText())));
        Assert.True(JsonNode.DeepEquals(changed, JsonNode.Parse((await FlowManagementSeed.GetAsync(browser, Path)).GetRawText())));
        Assert.Equal(0, await StoredTitleRetentionAsync(application));
        var flowId = await FlowManagementSeed.CreatedAsync(browser, "Contoso mirror", sourceId, targetId);
        var flow = await FlowManagementSeed.GetAsync(browser, $"/api/flows/{flowId}");
        Assert.Equal(60, FlowManagementSeed.NodeSettings(flow, "microsoft365.calendar.changes").GetProperty("daysAhead").GetInt32());
        var shape = FlowManagementSeed.NodeSettings(flow, "calendar.shape");
        Assert.Equal(("busyOnly", "(?)"), (shape.GetProperty("detailLevel").GetString(), shape.GetProperty("marks").GetProperty("unanswered").GetString()));
        Assert.Equal(45, FlowManagementSeed.NodeSettings(flow, "google.calendar.mirror").GetProperty("markerDelayMinutes").GetInt32());
        Assert.Equal(40, flow.GetProperty("definition").GetProperty("settings").GetProperty("guard").GetProperty("percent").GetInt32());
        var earlier = await FlowManagementSeed.GetAsync(browser, $"/api/flows/{earlierId}");
        Assert.Equal(120, FlowManagementSeed.NodeSettings(earlier, "microsoft365.calendar.changes").GetProperty("daysAhead").GetInt32());
        Assert.Equal(1, earlier.GetProperty("version").GetInt64());
    }

    [Theory]
    [InlineData("daysAhead", 400, "daysAhead", "outOfRange")]
    [InlineData("daysBack", -1, "daysBack", "outOfRange")]
    [InlineData("titleRetentionDays", 366, "titleRetentionDays", "outOfRange")]
    [InlineData("titleRetentionDays", -1, "titleRetentionDays", "outOfRange")]
    [InlineData("titleRetentionDays", "thirty", "titleRetentionDays", "wrongType")]
    [InlineData("detailLevel", "everything", "detailLevel", "notAllowed")]
    [InlineData("calendarName", "Clients", "calendarName", "unknown")]
    public async Task Put_DefaultThatIsNotAllowed_IsRefusedNamingItsFieldAndChangesNothing(string name, object value, string field, string code)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var before = await FlowManagementSeed.GetAsync(browser, Path);
        var changed = JsonNode.Parse(before.GetRawText())!.AsObject();
        changed[name] = JsonSerializer.SerializeToNode(value);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Put, Path, changed);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await FlowManagementSeed.JsonAsync(response);
        var only = Assert.Single(problem.GetProperty("problems").EnumerateArray());
        Assert.Equal((field, code), (only.GetProperty("field").GetString(), only.GetProperty("code").GetString()));
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _));
        Assert.Equal(before.GetRawText(), (await FlowManagementSeed.GetAsync(browser, Path)).GetRawText());
    }

    [Fact]
    public async Task Put_DefaultsWithoutOneSetting_IsRefusedNamingIt()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var changed = JsonNode.Parse((await FlowManagementSeed.GetAsync(browser, Path)).GetRawText())!.AsObject();
        changed.Remove("intervalMinutes");
        changed.Remove("titleRetentionDays");

        // Act
        using var response = await browser.SendAsync(HttpMethod.Put, Path, changed);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problems = (await FlowManagementSeed.JsonAsync(response)).GetProperty("problems").EnumerateArray()
            .Select(problem => (problem.GetProperty("field").GetString(), problem.GetProperty("code").GetString())).Order().ToList();
        Assert.Equal([("intervalMinutes", "required"), ("titleRetentionDays", "required")], problems);
    }

    private static async Task<int> StoredTitleRetentionAsync(CretFlowApplication application)
    {
        await using var scope = application.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<CretFlowDbContext>();
        return (await database.FlowDefaults.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).TitleRetentionDays;
    }

    private CretFlowApplication Application() => new CretFlowApplication(_directory).WithSyntheticProfiles().WithTimeProvider(_clock);
}

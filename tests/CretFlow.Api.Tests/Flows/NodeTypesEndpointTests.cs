using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CretFlow.Api.Flows;
using CretFlow.Api.Flows.Shape;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Google.Flows;
using CretFlow.Connectors.Microsoft365.Flows;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Flows;

// GET /api/node-types: the catalogue the connectors and the Flows part registered, with each type's schema and
// defaults (REQ-015).
public sealed class NodeTypesEndpointTests : IDisposable
{
    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task NodeTypes_SignedIn_AnswersTheThreeMirrorTypesWithSchemaAndDefaults()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Get, "/api/node-types");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var types = (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("nodeTypes").EnumerateArray().ToList();
        Assert.Equal(
            [("microsoft365.calendar.changes", "trigger", "microsoft365"), ("calendar.shape", "processor", null), ("google.calendar.mirror", "action", "google")],
            types.Select(type => (type.GetProperty("key").GetString()!, type.GetProperty("kind").GetString()!, type.GetProperty("connectionProvider").GetString())));
        Assert.All(types, type => Assert.Equal(NodeSettingsDeclaration.SchemaDialect, type.GetProperty("settingsSchema").GetProperty("$schema").GetString()));
        Assert.Equal(120, types[0].GetProperty("defaultSettings").GetProperty("daysAhead").GetInt32());
        Assert.Equal("[?]", types[1].GetProperty("defaultSettings").GetProperty("marks").GetProperty("unanswered").GetString());
        Assert.Equal(30, types[2].GetProperty("defaultSettings").GetProperty("markerDelayMinutes").GetInt32());
    }

    // REQ-019, third scenario, the settings half.
    [Fact]
    public async Task NodeTypes_TriggerSchema_SaysThatOnlyTheDefaultCalendarIsRead()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Get, "/api/node-types");

        // Assert
        var types = (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("nodeTypes");
        var trigger = types.EnumerateArray().Single(type => type.GetProperty("key").GetString() == Microsoft365CalendarChangesNodeType.TypeKey);
        Assert.Equal(
            "Reads the default calendar of the connected Microsoft 365 account only. Appointments in its other calendars are not read.",
            trigger.GetProperty("settingsSchema").GetProperty("description").GetString());
    }

    // Settings defaults and the node types' defaults are written in two places; they must say the same.
    [Fact]
    public void FlowDefaults_InitialRow_EqualsTheDefaultsOfTheNodeTypesAndTheFlowSettings()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var scope = application.Services.CreateScope();
        var catalogue = scope.ServiceProvider.GetRequiredService<NodeTypeCatalogue>();
        var defaults = FlowDefaults.Initial();

        // Act
        var trigger = Microsoft365CalendarChangesSettings.Read(catalogue.Find(Microsoft365CalendarChangesNodeType.TypeKey)!.DefaultSettings);
        var shape = CalendarShapeSettings.Read(catalogue.Find(CalendarShapeNodeType.TypeKey)!.DefaultSettings);
        var action = catalogue.Find(GoogleCalendarMirrorNodeType.TypeKey)!.DefaultSettings;
        var flow = FlowSettings.Read(FlowSettings.Declaration.Defaults);

        // Assert
        Assert.Equal((trigger.DaysBack, trigger.DaysAhead, trigger.IntervalMinutes), (defaults.DaysBack, defaults.DaysAhead, defaults.IntervalMinutes));
        Assert.Equal(
            (shape.DetailLevel, shape.UnansweredMark, shape.TentativeMark, shape.DeclinedMark, shape.MirrorDeclined, shape.PrivateAppointments),
            (defaults.DetailLevel, defaults.UnansweredMark, defaults.TentativeMark, defaults.DeclinedMark, defaults.MirrorDeclined, defaults.PrivateAppointments));
        Assert.Equal(GoogleCalendarMirrorSettings.RemindersNone, action.GetProperty(GoogleCalendarMirrorSettings.RemindersName).GetString());
        Assert.Equal(ReminderMode.None, defaults.Reminders);
        Assert.Equal((action.GetProperty("markerEnabled").GetBoolean(), action.GetProperty("markerDelayMinutes").GetInt32()), (defaults.MarkerEnabled, defaults.MarkerDelayMinutes));
        Assert.Equal((flow.GuardMinimum, flow.GuardPercent), (defaults.GuardMinimum, defaults.GuardPercent));
    }
}

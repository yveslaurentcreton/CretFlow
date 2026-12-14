using System.Net;
using System.Text.Json;
using CretFlow.Connectors.Flows;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests.Flows;

// The flows list with the fields of the overview's cards (REQ-047, the data half), and which flows use a connection.
public sealed class FlowListEndpointsTests : IDisposable
{
    private readonly TestDirectory _directory = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    public void Dispose() => _directory.Dispose();

    // REQ-047, third scenario, the data half: active mirrors inside the window are counted, retired ones and those
    // outside the window are not.
    [Fact]
    public async Task List_FlowWithThreeUnansweredMirrorsInItsWindow_CountsThemAndItsMirroredEvents()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);
        var flowId = await FlowManagementSeed.CreatedAsync(browser, "Contoso mirror", sourceId, targetId);
        var now = _clock.GetUtcNow().UtcDateTime;
        await FlowManagementSeed.LinkAsync(application, flowId, "unanswered-1", now.AddDays(1), MirrorMark.Unanswered);
        await FlowManagementSeed.LinkAsync(application, flowId, "unanswered-2", now.AddDays(30), MirrorMark.Unanswered);
        await FlowManagementSeed.LinkAsync(application, flowId, "unanswered-3", now.AddDays(-6), MirrorMark.Unanswered);
        await FlowManagementSeed.LinkAsync(application, flowId, "accepted-1", now.AddDays(2), MirrorMark.None);
        await FlowManagementSeed.LinkAsync(application, flowId, "tentative-1", now.AddDays(3), MirrorMark.Tentative);
        await FlowManagementSeed.LinkAsync(application, flowId, "beyond-window", now.AddDays(200), MirrorMark.Unanswered);
        await FlowManagementSeed.LinkAsync(application, flowId, "before-window", now.AddDays(-30), MirrorMark.Unanswered);
        await FlowManagementSeed.LinkAsync(application, flowId, "retired", now.AddDays(4), MirrorMark.Unanswered, retired: true);

        // Act
        var flow = Assert.Single(await FlowManagementSeed.FlowsAsync(browser));

        // Assert
        Assert.Equal(flowId, flow.GetProperty("id").GetGuid());
        Assert.Equal("Contoso mirror", flow.GetProperty("name").GetString());
        Assert.Equal("disabled", flow.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, flow.GetProperty("pauseReason").ValueKind);
        Assert.Equal(("Contoso", "Fabrikam", FlowManagementSeed.TargetCalendarName), (flow.GetProperty("sourceConnectionLabel").GetString(), flow.GetProperty("targetConnectionLabel").GetString(), flow.GetProperty("targetCalendarName").GetString()));
        Assert.Equal((sourceId, targetId), (flow.GetProperty("sourceConnectionId").GetGuid(), flow.GetProperty("targetConnectionId").GetGuid()));
        Assert.Equal(5, flow.GetProperty("mirroredCount").GetInt32());
        Assert.Equal(3, flow.GetProperty("unansweredCount").GetInt32());
        Assert.False(flow.GetProperty("late").GetBoolean());
        Assert.False(flow.GetProperty("running").GetBoolean());
        Assert.Equal(JsonValueKind.Null, flow.GetProperty("progress").ValueKind);
        foreach (var time in new[] { "lastRunAt", "lastChangeAt", "lastRebaselineAt" })
        {
            Assert.Equal(JsonValueKind.Null, flow.GetProperty(time).ValueKind);
        }
    }

    // REQ-047, second scenario, the data half: late is an enabled flow whose last successful run is older than three
    // intervals; a disabled one is never late.
    [Fact]
    public async Task List_EnabledFlowWhoseLastSuccessfulRunIsOlderThanThreeIntervals_IsLate()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var now = _clock.GetUtcNow().UtcDateTime;
        var late = await FlowWithLastSuccessAsync(application, browser, "Contoso", now.AddMinutes(-7), enable: true);
        var current = await FlowWithLastSuccessAsync(application, browser, "Fabrikam", now.AddMinutes(-5), enable: true);
        var disabled = await FlowWithLastSuccessAsync(application, browser, "Northwind Traders", now.AddDays(-1), enable: false);

        // Act
        var flows = (await FlowManagementSeed.FlowsAsync(browser)).ToDictionary(flow => flow.GetProperty("id").GetGuid());

        // Assert
        Assert.True(flows[late].GetProperty("late").GetBoolean());
        Assert.Equal("active", flows[late].GetProperty("state").GetString());
        Assert.Equal(now.AddMinutes(-7), flows[late].GetProperty("lastRunAt").GetDateTime().ToUniversalTime());
        Assert.False(flows[current].GetProperty("late").GetBoolean());
        Assert.False(flows[disabled].GetProperty("late").GetBoolean());
    }

    [Fact]
    public async Task List_SignedInWithoutFlows_AnswersAnEmptyList()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        var flows = await FlowManagementSeed.FlowsAsync(browser);

        // Assert
        Assert.Empty(flows);
    }

    // The "Used by" column, and removal refused while a flow uses the connection.
    [Fact]
    public async Task Connections_UsedByAFlow_ListItOnBothConnectionsAndRefuseTheirRemoval()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application);
        var unusedId = await FlowManagementSeed.GoogleWithTargetAsync(application, "Northwind Traders");
        var flowId = await FlowManagementSeed.CreatedAsync(browser, "Contoso mirror", sourceId, targetId);

        // Act
        var listed = (await FlowManagementSeed.GetAsync(browser, "/api/connections")).GetProperty("connections").EnumerateArray()
            .ToDictionary(connection => connection.GetProperty("id").GetGuid(), connection => connection.GetProperty("usedBy"));
        var single = (await FlowManagementSeed.GetAsync(browser, $"/api/connections/{targetId}")).GetProperty("usedBy");
        var removeSource = await browser.StatusAsync(HttpMethod.Delete, $"/api/connections/{sourceId}");
        var removeTarget = await browser.StatusAsync(HttpMethod.Delete, $"/api/connections/{targetId}");
        var removeUnused = await browser.StatusAsync(HttpMethod.Delete, $"/api/connections/{unusedId}");

        // Assert
        foreach (var usedBy in new[] { listed[sourceId], listed[targetId], single })
        {
            var user = Assert.Single(usedBy.EnumerateArray());
            Assert.Equal((flowId, "Contoso mirror"), (user.GetProperty("id").GetGuid(), user.GetProperty("name").GetString()));
        }

        Assert.Empty(listed[unusedId].EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, removeSource);
        Assert.Equal(HttpStatusCode.Conflict, removeTarget);
        Assert.Equal(HttpStatusCode.NoContent, removeUnused);
        Assert.Equal(2, (await FlowManagementSeed.GetAsync(browser, "/api/connections")).GetProperty("connections").GetArrayLength());
    }

    private static async Task<Guid> FlowWithLastSuccessAsync(CretFlowApplication application, Browser browser, string label, DateTime lastSuccess, bool enable)
    {
        var (sourceId, targetId) = await FlowManagementSeed.ConnectionsAsync(application, label, label + " target");
        var flowId = await FlowManagementSeed.CreatedAsync(browser, label + " mirror", sourceId, targetId);
        await FlowManagementSeed.ChangeFlowAsync(application, flowId, flow =>
        {
            if (enable)
            {
                flow.Enable(lastSuccess);
            }

            flow.RecordRun(lastSuccess, succeeded: true, lastSuccess.AddMinutes(2));
        });
        return flowId;
    }

    private CretFlowApplication Application() => new CretFlowApplication(_directory).WithSyntheticProfiles().WithTimeProvider(_clock);
}

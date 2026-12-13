using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Flows;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Flows;

// What the tests of the template, the flows list and the flow defaults need beside FlowSeed: a Google connection with
// a target calendar, a connection set aside, mirrors of a flow and the end of a run, written through the entities.
internal static class FlowManagementSeed
{
    public const string TemplateKey = "calendarMirror";
    public const string TargetCalendarId = "synthetic-calendar-clients";
    public const string TargetCalendarName = "Clients";

    // A connected Microsoft 365 source with Calendars.ReadBasic and a connected Google target with a target calendar.
    public static async Task<(Guid SourceId, Guid TargetId)> ConnectionsAsync(CretFlowApplication application, string sourceLabel = "Contoso", string targetLabel = "Fabrikam")
    {
        var sourceId = await FlowSeed.Microsoft365Async(application, sourceLabel, Connectors.Microsoft365.Microsoft365Scopes.CalendarsReadBasic);
        var targetId = await GoogleWithTargetAsync(application, targetLabel);
        return (sourceId, targetId);
    }

    public static async Task<Guid> GoogleWithTargetAsync(CretFlowApplication application, string label)
    {
        var targetId = await FlowSeed.GoogleAsync(application, label);
        await ChangeConnectionAsync(application, targetId, connection => Assert.IsType<ConnectionChange.Applied>(connection.ChooseTargetCalendar(TargetCalendarId, TargetCalendarName)));
        return targetId;
    }

    public static Task RequireReauthorizationAsync(CretFlowApplication application, Guid connectionId) =>
        ChangeConnectionAsync(application, connectionId, connection => Assert.IsType<ConnectionChange.Applied>(connection.RequireReauthorization(ReauthorizationReason.GrantRejected, "synthetic-provider-code")));

    public static async Task ChangeConnectionAsync(CretFlowApplication application, Guid connectionId, Action<Connection> change)
    {
        await using var scope = application.Services.CreateAsyncScope();
        var connection = await scope.ServiceProvider.GetRequiredService<IConnectionRepository>().FindAsync(connectionId, TestContext.Current.CancellationToken);
        change(connection!);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    public static async Task ChangeFlowAsync(CretFlowApplication application, Guid flowId, Action<Flow> change)
    {
        await using var scope = application.Services.CreateAsyncScope();
        var flow = await scope.ServiceProvider.GetRequiredService<IFlowRepository>().FindAsync(flowId, TestContext.Current.CancellationToken);
        change(flow!);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    // One mirror of the flow: its event from start for half an hour, with the mark its title carries.
    public static async Task LinkAsync(CretFlowApplication application, Guid flowId, string sourceKey, DateTime startUtc, MirrorMark mark, bool retired = false)
    {
        await using var scope = application.Services.CreateAsyncScope();
        var link = Link.Create(
            Guid.NewGuid(),
            flowId,
            sourceKey,
            new LinkEntry { TargetId = "target-" + sourceKey, Generation = 0, ContentHash = "hash-" + sourceKey, StartUtc = startUtc, EndUtc = startUtc.AddMinutes(30) },
            mark,
            startUtc);
        if (retired)
        {
            link.Retire();
        }

        scope.ServiceProvider.GetRequiredService<CretFlowDbContext>().Links.Add(link);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    public static async Task<HttpResponseMessage> CreateAsync(Browser browser, string name, Guid sourceId, Guid targetId, object? settings = null) =>
        await browser.SendAsync(HttpMethod.Post, "/api/flows", new { template = TemplateKey, name, sourceConnectionId = sourceId, targetConnectionId = targetId, settings });

    public static async Task<Guid> CreatedAsync(Browser browser, string name, Guid sourceId, Guid targetId, object? settings = null)
    {
        using var response = await CreateAsync(browser, name, sourceId, targetId, settings);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    public static async Task<JsonElement> GetAsync(Browser browser, string path)
    {
        using var response = await browser.SendAsync(HttpMethod.Get, path);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path} answered {response.StatusCode}.");
        return await JsonAsync(response);
    }

    public static async Task<List<JsonElement>> FlowsAsync(Browser browser) =>
        [.. (await GetAsync(browser, "/api/flows")).GetProperty("flows").EnumerateArray()];

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

    // The settings of the node with this type in a flow's definition, as GET /api/flows/{id} answers it.
    public static JsonElement NodeSettings(JsonElement flow, string type) =>
        flow.GetProperty("definition").GetProperty("nodes").EnumerateArray().Single(node => node.GetProperty("type").GetString() == type).GetProperty("settings");
}

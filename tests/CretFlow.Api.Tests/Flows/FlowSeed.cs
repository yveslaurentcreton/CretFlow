using System.Text.Json.Nodes;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Microsoft365;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Flows;

// Connections with the scopes a test needs and a stored flow of the three mirror nodes, written through the entities
// as the use cases of the later stories will write them. The values are plainly synthetic.
internal static class FlowSeed
{
    public const string CalendarId = "synthetic-calendar-1";
    public const string CalendarName = "Clients";

    public static readonly DateTime CreatedAt = new(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);

    public static Task<Guid> Microsoft365Async(CretFlowApplication application, string label, params string[] calendarScopes) =>
        ConnectionAsync(application, label, ProviderKeys.Microsoft365, [Microsoft365Scopes.OfflineAccess, Microsoft365Scopes.OpenId, .. calendarScopes]);

    public static Task<Guid> GoogleAsync(CretFlowApplication application, string label) =>
        ConnectionAsync(application, label, ProviderKeys.Google, ["openid", "email", "https://www.googleapis.com/auth/calendar.app.created"]);

    // The mirror's three nodes, joined in order, with every default; tests change what they need.
    public static JsonObject Definition(Guid sourceConnectionId, Guid targetConnectionId) => new()
    {
        ["nodes"] = new JsonArray
        {
            Node("source", "microsoft365.calendar.changes", sourceConnectionId, new JsonObject { ["daysBack"] = 7, ["daysAhead"] = 120, ["intervalMinutes"] = 2 }, x: 0),
            Node("shape", "calendar.shape", null, new JsonObject
            {
                ["detailLevel"] = "titleTimeLocation",
                ["marks"] = new JsonObject { ["unanswered"] = "[?]", ["tentative"] = "[~]", ["declined"] = "[x]" },
                ["mirrorDeclined"] = false,
                ["privateAppointments"] = "mask",
            }, x: 240),
            Node("target", "google.calendar.mirror", targetConnectionId, new JsonObject
            {
                ["calendarId"] = CalendarId,
                ["calendarName"] = CalendarName,
                ["reminders"] = "none",
                ["markerEnabled"] = true,
                ["markerDelayMinutes"] = 30,
            }, x: 480),
        },
        ["edges"] = new JsonArray
        {
            new JsonObject { ["from"] = "source", ["to"] = "shape" },
            new JsonObject { ["from"] = "shape", ["to"] = "target" },
        },
        ["settings"] = new JsonObject { ["guard"] = new JsonObject { ["minimum"] = 20, ["percent"] = 25 } },
    };

    public static JsonObject Node(string id, string type, Guid? connectionId, JsonObject settings, double x) => new()
    {
        ["id"] = id,
        ["type"] = type,
        ["connectionId"] = connectionId is { } value ? JsonValue.Create(value) : null,
        ["settings"] = settings,
        ["position"] = new JsonObject { ["x"] = x, ["y"] = 0 },
    };

    public static JsonObject NodeSettings(JsonObject definition, string nodeId) =>
        definition["nodes"]!.AsArray().Single(node => (string?)node!["id"] == nodeId)!["settings"]!.AsObject();

    public static async Task<Guid> FlowAsync(CretFlowApplication application, JsonObject definition, string name = "Contoso mirror")
    {
        await using var scope = application.Services.CreateAsyncScope();
        var flow = Flow.Create(Guid.NewGuid(), name, FlowDefinition.FromJson(definition.ToJsonString()), CreatedAt);
        scope.ServiceProvider.GetRequiredService<IFlowRepository>().Add(flow);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        return flow.Id;
    }

    // A disabled flow over two new connections; the source holds Calendars.ReadBasic unless told otherwise.
    public static async Task<(Guid FlowId, Guid SourceId, Guid TargetId, JsonObject Definition)> MirrorAsync(CretFlowApplication application, string sourceScope = Microsoft365Scopes.CalendarsReadBasic)
    {
        var sourceId = await Microsoft365Async(application, "Contoso", sourceScope);
        var targetId = await GoogleAsync(application, "Fabrikam");
        var definition = Definition(sourceId, targetId);
        return (await FlowAsync(application, definition), sourceId, targetId, definition);
    }

    private static async Task<Guid> ConnectionAsync(CretFlowApplication application, string label, string provider, string[] scopes)
    {
        await using var scope = application.Services.CreateAsyncScope();
        var protector = scope.ServiceProvider.GetRequiredService<ICredentialProtector>();
        var settings = provider == ProviderKeys.Google
            ? new ProviderSettings { ClientId = $"client-of-{label.ToLowerInvariant()}", CalendarAccess = CalendarAccess.Created, RedirectChoice = RedirectChoice.Localhost }
            : new ProviderSettings { ClientId = $"client-of-{label.ToLowerInvariant()}", TenantId = ConnectionSeed.TenantId, Shape = RegistrationShape.Web, RedirectChoice = RedirectChoice.Public };
        var connection = Connection.Create(
            Guid.NewGuid(),
            provider,
            label,
            new ConnectionAppDetails(settings, protector.Protect(CredentialKind.ClientSecret, "synthetic-client-secret-1"), null),
            scopes);
        Assert.IsType<AuthorizationCompletion.Completed>(connection.CompleteAuthorization(
            new AuthorizationGrant
            {
                Account = new AuthorizedAccount($"synthetic-account-of-{label.ToLowerInvariant()}", ConnectionSeed.AccountName),
                RefreshToken = protector.Protect(CredentialKind.RefreshToken, "synthetic-refresh-token-1"),
                GrantedScopes = scopes.ToHashSet(StringComparer.Ordinal),
            },
            ConnectionSeed.ConsentedAt));
        scope.ServiceProvider.GetRequiredService<IConnectionRepository>().Add(connection);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        return connection.Id;
    }
}

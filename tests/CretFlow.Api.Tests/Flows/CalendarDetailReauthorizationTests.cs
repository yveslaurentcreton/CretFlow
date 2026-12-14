using System.Net;
using System.Text.Json;
using CretFlow.Connectors.Microsoft365;
using CretFlow.Connectors.Tests;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests.Flows;

// The scope change for detail level "full" (REQ-007, REQ-032): Calendars.Read replaces Calendars.ReadBasic in the
// connection's required scopes only when the re-authorization that grants it succeeds, so the flow keeps running on
// its previous definition until then. With the connector's own Microsoft 365 profile against the fake token endpoint.
public sealed class CalendarDetailReauthorizationTests : IDisposable
{
    private const string TenantId = "00000000-0000-0000-0000-000000000001";
    private const string WebClientId = "00000000-0000-0000-0000-00000000000a";
    private const string ObjectId = "00000000-0000-0000-0000-000000000011";
    private const string BasicScope = "offline_access openid profile https://graph.microsoft.com/Calendars.ReadBasic";
    private const string FullScope = "offline_access openid profile https://graph.microsoft.com/Calendars.Read";

    private readonly TestDirectory _directory = new();
    private readonly FakeTokenEndpoint _tokenEndpoint = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    public CalendarDetailReauthorizationTests()
    {
        _tokenEndpoint.AccountKey = ObjectId;
        _tokenEndpoint.IdTokens = (clientId, accountKey) => SyntheticIdToken.Microsoft(TenantId, accountKey, clientId, "alex@contoso.example");
    }

    public void Dispose() => _directory.Dispose();

    // REQ-007, second scenario.
    [Fact]
    public async Task SwitchToFull_ConnectionWithOnlyReadBasic_IsRefusedUntilTheReauthorizationForCalendarsReadSucceeds()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var sourceId = await ConnectedWebAsync(browser);
        var targetId = await FlowManagementSeed.GoogleWithTargetAsync(application, "Fabrikam");
        var definition = FlowSeed.Definition(sourceId, targetId);
        var flowId = await FlowSeed.FlowAsync(application, definition);
        await FlowManagementSeed.ChangeFlowAsync(application, flowId, flow => flow.Enable(_clock.GetUtcNow().UtcDateTime));
        FlowSeed.NodeSettings(definition, "shape")["detailLevel"] = "full";

        // Act: the save, a re-authorization that grants only Calendars.ReadBasic, then one that grants Calendars.Read.
        using var refused = await SaveAsync(browser, flowId, definition);
        var refusedFlow = await FlowManagementSeed.GetAsync(browser, $"/api/flows/{flowId}");
        _tokenEndpoint.GrantedScopes = ["openid", "profile", Microsoft365Scopes.CalendarsReadBasic];
        var (failedStart, failedRedirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, sourceId, new { redirectChoice = "public", calendarDetail = "full" });
        failedRedirect.Dispose();
        var failedOutcome = await OAuthFlow.OutcomeAsync(browser, sourceId, failedStart.AuthorizationId);
        var afterFailure = await OAuthFlow.ConnectionAsync(browser, sourceId);
        using var refusedAgain = await SaveAsync(browser, flowId, definition);
        _tokenEndpoint.GrantedScopes = null;
        var (grantedStart, grantedRedirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, sourceId, new { redirectChoice = "public", calendarDetail = "full" });
        grantedRedirect.Dispose();
        var afterGrant = await OAuthFlow.ConnectionAsync(browser, sourceId);
        using var saved = await SaveAsync(browser, flowId, definition);

        // Assert: refused naming Calendars.Read; the flow stays active at its version 1, as runs read it.
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var problem = await FlowManagementSeed.JsonAsync(refused);
        Assert.Equal("reauthorizationRequired", problem.GetProperty("reason").GetString());
        Assert.Equal(Microsoft365Scopes.CalendarsRead, Assert.Single(problem.GetProperty("scopes").EnumerateArray()).GetString());
        Assert.Equal((1L, "active"), (refusedFlow.GetProperty("version").GetInt64(), refusedFlow.GetProperty("state").GetString()));
        Assert.Equal("titleTimeLocation", FlowManagementSeed.NodeSettings(refusedFlow, "calendar.shape").GetProperty("detailLevel").GetString());

        // Both re-authorizations ask for Calendars.Read and not Calendars.ReadBasic.
        Assert.Equal(FullScope, QueryHelpers.ParseQuery(failedStart.AuthorizationUrl.Query)["scope"]);
        Assert.Equal(FullScope, QueryHelpers.ParseQuery(grantedStart.AuthorizationUrl.Query)["scope"]);

        // The failed one leaves the required and granted scopes as they were, and the connection connected.
        Assert.Equal("scopeMissing", failedOutcome.GetProperty("reason").GetString());
        Assert.Equal("connected", afterFailure.GetProperty("state").GetString());
        Assert.Equal(BasicRequired, Scopes(afterFailure, "requiredScopes"));
        Assert.DoesNotContain(Microsoft365Scopes.CalendarsRead, Scopes(afterFailure, "grantedScopes"));
        Assert.Equal(HttpStatusCode.Conflict, refusedAgain.StatusCode);

        // The successful one replaces Calendars.ReadBasic with Calendars.Read, and the same save then passes.
        Assert.Equal(FullRequired, Scopes(afterGrant, "requiredScopes"));
        Assert.Contains(Microsoft365Scopes.CalendarsRead, Scopes(afterGrant, "grantedScopes"));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(2, (await FlowManagementSeed.JsonAsync(saved)).GetProperty("version").GetInt64());
    }

    // REQ-032, first scenario, the scope half; REQ-007, first scenario, kept green.
    [Fact]
    public async Task NewConnection_NoFlowAtFull_AsksForCalendarsReadBasicAndHoldsNoCalendarsRead()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);

        // Act
        var connectionId = await CreateWebAsync(browser);
        var (started, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
        redirect.Dispose();
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);

        // Assert
        Assert.Equal(BasicScope, QueryHelpers.ParseQuery(started.AuthorizationUrl.Query)["scope"]);
        Assert.Equal("connected", connection.GetProperty("state").GetString());
        Assert.Equal(BasicRequired, Scopes(connection, "requiredScopes"));
        Assert.DoesNotContain(Microsoft365Scopes.CalendarsRead, Scopes(connection, "grantedScopes"));
    }

    // A re-authorization that does not name the detail keeps the connection's: one that requires Calendars.Read goes
    // on asking for it, also with new app details.
    [Fact]
    public async Task Reauthorization_WithoutCalendarDetail_KeepsTheConnectionsCalendarScope()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedWebAsync(browser, new { redirectChoice = "public", calendarDetail = "full" });

        // Act
        var plain = await OAuthFlow.StartAsync(browser, connectionId);
        var withNewDetails = await OAuthFlow.StartAsync(browser, connectionId, new
        {
            redirectChoice = "public",
            providerSettings = new { clientId = WebClientId, tenantId = TenantId, shape = "web" },
            secret = "synthetic-client-secret-2",
        });

        // Assert
        Assert.Equal(FullScope, QueryHelpers.ParseQuery(plain.AuthorizationUrl.Query)["scope"]);
        Assert.Equal(FullScope, QueryHelpers.ParseQuery(withNewDetails.AuthorizationUrl.Query)["scope"]);
    }

    // Back to basic while no flow on the connection reads at "full": the narrower scope is asked for, and it replaces
    // Calendars.Read once granted.
    [Fact]
    public async Task Reauthorization_WithCalendarDetailBasic_ReplacesCalendarsReadWithCalendarsReadBasic()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedWebAsync(browser, new { redirectChoice = "public", calendarDetail = "full" });
        await FlowSeed.FlowAsync(application, FlowSeed.Definition(connectionId, await FlowManagementSeed.GoogleWithTargetAsync(application, "Fabrikam")));

        // Act
        var (started, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId, new { redirectChoice = "public", calendarDetail = "basic" });
        redirect.Dispose();
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);

        // Assert
        Assert.Equal(BasicScope, QueryHelpers.ParseQuery(started.AuthorizationUrl.Query)["scope"]);
        Assert.Equal(BasicRequired, Scopes(connection, "requiredScopes"));
    }

    // Back to basic while a flow at "full" reads the connection would leave that flow without Calendars.Read: refused
    // naming the flow, and nothing is started or changed.
    [Fact]
    public async Task Reauthorization_WithCalendarDetailBasic_WhileAFlowAtFullReadsTheConnection_IsRefusedNamingTheFlow()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedWebAsync(browser, new { redirectChoice = "public", calendarDetail = "full" });
        var definition = FlowSeed.Definition(connectionId, await FlowManagementSeed.GoogleWithTargetAsync(application, "Fabrikam"));
        FlowSeed.NodeSettings(definition, "shape")["detailLevel"] = "full";
        var flowId = await FlowSeed.FlowAsync(application, definition);
        var pendingBefore = SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM PendingAuthorizations");

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/connections/{connectionId}/authorization", new { redirectChoice = "public", calendarDetail = "basic" });
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await FlowManagementSeed.JsonAsync(response);
        Assert.Equal("fullDetailInUse", problem.GetProperty("reason").GetString());
        var user = Assert.Single(problem.GetProperty("flows").EnumerateArray());
        Assert.Equal((flowId, "Contoso mirror"), (user.GetProperty("id").GetGuid(), user.GetProperty("name").GetString()));
        Assert.Equal(pendingBefore, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM PendingAuthorizations"));
        Assert.Equal(FullRequired, Scopes(connection, "requiredScopes"));
    }

    // S-046, the narrowing race: a flow saved at "full" after a re-authorization back to basic started, while the
    // connection still grants Calendars.Read, would be left on a connection without it. The completion refuses to narrow
    // the connection, naming the flow, before it redeems the code; the connection keeps Calendars.Read.
    [Fact]
    public async Task Reauthorization_WithCalendarDetailBasic_FlowSavedAtFullWhileItWasPending_IsRefusedAndKeepsCalendarsRead()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedWebAsync(browser, new { redirectChoice = "public", calendarDetail = "full" });
        var definition = FlowSeed.Definition(connectionId, await FlowManagementSeed.GoogleWithTargetAsync(application, "Fabrikam"));
        var flowId = await FlowSeed.FlowAsync(application, definition);
        var started = await OAuthFlow.StartAsync(browser, connectionId, new { redirectChoice = "public", calendarDetail = "basic" });
        FlowSeed.NodeSettings(definition, "shape")["detailLevel"] = "full";
        using var saved = await SaveAsync(browser, flowId, definition);
        var code = _tokenEndpoint.SignIn(started.AuthorizationUrl);
        var redemptionsBefore = _tokenEndpoint.Requests.Count(request => request.GrantType == "authorization_code");

        // Act
        (await OAuthFlow.CallbackAsync(browser, OAuthFlow.Query(code, started.State))).Dispose();
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);

        // Assert
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(("failed", "fullDetailInUse"), (outcome.GetProperty("status").GetString(), outcome.GetProperty("reason").GetString()));
        Assert.Contains("Contoso mirror", outcome.GetProperty("explanation").GetString(), StringComparison.Ordinal);
        Assert.Equal(redemptionsBefore, _tokenEndpoint.Requests.Count(request => request.GrantType == "authorization_code"));
        Assert.Equal("connected", connection.GetProperty("state").GetString());
        Assert.Equal(FullRequired, Scopes(connection, "requiredScopes"));
        Assert.Contains(Microsoft365Scopes.CalendarsRead, Scopes(connection, "grantedScopes"));
    }

    // The check at completion refuses only a narrowing: a re-authorization with new app details that keeps "full" while a
    // flow reads the connection at "full" completes.
    [Fact]
    public async Task Reauthorization_WithNewAppDetailsKeepingFull_WhileAFlowAtFullReadsTheConnection_Completes()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedWebAsync(browser, new { redirectChoice = "public", calendarDetail = "full" });
        var definition = FlowSeed.Definition(connectionId, await FlowManagementSeed.GoogleWithTargetAsync(application, "Fabrikam"));
        FlowSeed.NodeSettings(definition, "shape")["detailLevel"] = "full";
        await FlowSeed.FlowAsync(application, definition);
        _tokenEndpoint.ExpectSecret(WebClientId, "synthetic-client-secret-2");

        // Act
        var (started, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId, new
        {
            redirectChoice = "public",
            calendarDetail = "full",
            providerSettings = new { clientId = WebClientId, tenantId = TenantId, shape = "web" },
            secret = "synthetic-client-secret-2",
        });
        redirect.Dispose();
        var outcome = await OAuthFlow.OutcomeAsync(browser, connectionId, started.AuthorizationId);
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);

        // Assert
        Assert.Equal("completed", outcome.GetProperty("status").GetString());
        Assert.Equal("connected", connection.GetProperty("state").GetString());
        Assert.Equal(FullRequired, Scopes(connection, "requiredScopes"));
    }

    [Fact]
    public async Task Start_UnknownCalendarDetail_IsRefusedNamingTheField()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await CreateWebAsync(browser);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/connections/{connectionId}/authorization", new { redirectChoice = "public", calendarDetail = "everything" });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await FlowManagementSeed.JsonAsync(response)).GetProperty("errors").TryGetProperty("calendarDetail", out _));
    }

    private static readonly string[] BasicRequired = [Microsoft365Scopes.CalendarsReadBasic, "offline_access", "openid"];

    private static readonly string[] FullRequired = [Microsoft365Scopes.CalendarsRead, "offline_access", "openid"];

    private static List<string> Scopes(JsonElement connection, string name) =>
        [.. connection.GetProperty(name).EnumerateArray().Select(scope => scope.GetString()!)];

    private async Task<Guid> CreateWebAsync(Browser browser)
    {
        _tokenEndpoint.ExpectSecret(WebClientId, OAuthFlow.ClientSecret);
        return await ConnectionEndpointsTests.CreateAsync(browser, new
        {
            label = "Contoso",
            provider = "microsoft365",
            providerSettings = new { clientId = WebClientId, tenantId = TenantId, shape = "web", redirectChoice = "public" },
            secret = OAuthFlow.ClientSecret,
        });
    }

    private async Task<Guid> ConnectedWebAsync(Browser browser, object? start = null)
    {
        var connectionId = await CreateWebAsync(browser);
        var (_, redirect) = await OAuthFlow.AuthorizeAsync(browser, _tokenEndpoint, connectionId, start);
        redirect.Dispose();
        Assert.Equal("connected", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
        return connectionId;
    }

    private static Task<HttpResponseMessage> SaveAsync(Browser browser, Guid flowId, System.Text.Json.Nodes.JsonObject definition) =>
        browser.SendAsync(HttpMethod.Put, $"/api/flows/{flowId}/definition", new { definition, expectedVersion = 1 });

    private CretFlowApplication Application() => new CretFlowApplication(_directory).WithTokenEndpoint(_tokenEndpoint).WithTimeProvider(_clock);
}

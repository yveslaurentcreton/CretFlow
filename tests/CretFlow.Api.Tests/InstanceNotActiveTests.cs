using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// Only the instance that holds the instance lease works on connections (REQ-044, S-043). A second CretFlow process on
// the same data directory refuses every request under /api/connections and does nothing at the OAuth redirect, so it
// cannot set the running instance's connections aside or store values that the running instance's keys cannot read.
public sealed class InstanceNotActiveTests : IDisposable
{
    private static readonly string[] WatchedTables = ["Connections", "PendingAuthorizations", "AttentionItems", "ConnectionCalendars"];

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    // The review's scenario: the second instance has another key ring, so nothing it reads would decrypt.
    [Fact]
    public async Task CalendarList_OnASecondInstanceWithAnotherKeyRing_AnswersInstanceNotActiveAndLeavesTheConnection()
    {
        // Arrange
        var connectionId = await SeedAsync(provider: ProviderKeys.Google);
        SqliteFile.Execute(_directory.DatabasePath, "UPDATE Connections SET CalendarAccess = 'Owned'");
        using var first = new CretFlowApplication(_directory).WithSyntheticProfiles();
        first.Start();
        using var second = SecondInstance(OtherKeyRing());
        using var browser = new Browser(second);
        Assert.Equal(HttpStatusCode.NoContent, await browser.SignInAsync());
        var before = ConnectionRow(connectionId);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Get, $"/api/connections/{connectionId}/calendars");

        // Assert
        await AssertInstanceNotActiveAsync(response);
        Assert.Equal(before, ConnectionRow(connectionId));
        Assert.Equal(("Connected", null), (before.State, before.Reason));
    }

    [Fact]
    public async Task EveryConnectionEndpoint_OnTheInstanceWithoutTheLease_AnswersInstanceNotActiveAndChangesNothing()
    {
        // Arrange
        var tokenEndpoint = new FakeTokenEndpoint();
        var calendar = new FakeGoogleCalendar();
        var (connectionId, authorizationId) = await SeedEverythingAsync(tokenEndpoint);
        var requestsBefore = tokenEndpoint.RequestCount;
        using var first = new CretFlowApplication(_directory).WithSyntheticProfiles();
        first.Start();
        using var second = new CretFlowApplication(_directory).WithSyntheticProfiles().WithTokenEndpoint(tokenEndpoint).WithGoogleCalendar(calendar);
        using var browser = new Browser(second);
        Assert.Equal(HttpStatusCode.NoContent, await browser.SignInAsync());
        var before = Tables();
        var requests = ConnectionEndpoints(second)
            .SelectMany(endpoint => Methods(endpoint).Select(method => (Method: method, Path: SamplePath(endpoint, connectionId, authorizationId))))
            .ToList();

        // Act
        var answers = new List<(string Request, HttpResponseMessage Response)>();
        foreach (var (method, path) in requests)
        {
            answers.Add(($"{method} {path}", await browser.SendAsync(new HttpMethod(method), path, SampleBody(method, path))));
        }

        // Assert
        Assert.True(requests.Count >= 14, $"Only {requests.Count} requests under {ConnectionRoutes.Prefix}.");
        foreach (var (request, response) in answers)
        {
            using (response)
            {
                Assert.True(response.StatusCode == HttpStatusCode.ServiceUnavailable, $"{request} answered {response.StatusCode}.");
                await AssertInstanceNotActiveAsync(response);
            }
        }

        Assert.Equal(before, Tables());
        Assert.Equal(requestsBefore, tokenEndpoint.RequestCount);
        Assert.Empty(calendar.Requests);
    }

    [Fact]
    public async Task Redirect_OnTheInstanceWithoutTheLease_RedeemsNothingAndSendsTheBrowserToTheInvalidPage()
    {
        // Arrange
        var tokenEndpoint = new FakeTokenEndpoint();
        using var first = new CretFlowApplication(_directory).WithSyntheticProfiles().WithTokenEndpoint(tokenEndpoint);
        using var firstBrowser = await Browser.WithOwnerAsync(first);
        var connectionId = await OAuthFlow.CreateConnectionAsync(firstBrowser, tokenEndpoint);
        var started = await OAuthFlow.StartAsync(firstBrowser, connectionId);
        var code = tokenEndpoint.SignIn(started.AuthorizationUrl);
        using var second = new CretFlowApplication(_directory).WithSyntheticProfiles().WithTokenEndpoint(tokenEndpoint);
        using var browser = new Browser(second);
        browser.Cookies.Add(firstBrowser.Cookies.GetAllCookies());
        Assert.Equal(HttpStatusCode.OK, await browser.StatusAsync(HttpMethod.Get, "/api/session"));

        foreach (var path in AuthorizationRoutes.CallbackPaths)
        {
            var warningsBefore = Warnings(second).Count;

            // Act
            using var redirect = await OAuthFlow.CallbackAsync(browser, OAuthFlow.Query(code, started.State), path);

            // Assert
            Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
            Assert.Equal(OAuthFlow.InvalidPage, redirect.Headers.Location?.AbsoluteUri);
            var warning = Assert.Single(Warnings(second).Skip(warningsBefore));
            Assert.Equal("The OAuth redirect reached an instance that does not hold the instance lease; nothing was looked up or redeemed", warning.Message);
        }

        Assert.Equal(0, tokenEndpoint.RequestCount);
        Assert.Equal("pending", (await OAuthFlow.OutcomeAsync(firstBrowser, connectionId, started.AuthorizationId)).GetProperty("status").GetString());
        Assert.DoesNotContain(second.Logs.Entries, entry => entry.Message.Contains(code, StringComparison.Ordinal) || entry.Message.Contains(started.State, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Request_AfterTheInstanceWithTheLeaseStopped_IsAnsweredWithoutWaitingForARenewal()
    {
        // Arrange
        var connectionId = await SeedAsync();
        using var first = new CretFlowApplication(_directory).WithSyntheticProfiles();
        first.Start();
        using var second = SecondInstance();
        using var browser = new Browser(second);
        Assert.Equal(HttpStatusCode.NoContent, await browser.SignInAsync());
        using (var refused = await browser.SendAsync(HttpMethod.Get, $"/api/connections/{connectionId}"))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        }

        // Act
        first.Dispose();
        using var response = await browser.SendAsync(HttpMethod.Get, $"/api/connections/{connectionId}");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(second.Services.GetRequiredService<InstanceLeaseHolder>().IsHeld);
    }

    // The renewal service is left out, so nothing but the request renews the lease after the jump.
    [Fact]
    public async Task Request_OnASingleInstanceAfterTheClockJumpedPastTheLease_IsAnsweredNormally()
    {
        // Arrange
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles().WithTimeProvider(clock).WithoutHostedService<InstanceLeaseService>();
        using var browser = await Browser.WithOwnerAsync(application);
        var lease = application.Services.GetRequiredService<InstanceLeaseHolder>();
        await lease.TakeOrRenewAsync(TestContext.Current.CancellationToken);
        Assert.True(lease.IsHeld);
        clock.Advance(InstanceLeaseHolder.Duration + TimeSpan.FromHours(6));
        Assert.False(lease.IsHeld);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Get, "/api/connections");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(lease.IsHeld);
    }

    [Fact]
    public async Task Request_WithoutSessionOrAntiforgeryToken_OnTheInstanceWithoutTheLease_IsRefusedAsBefore()
    {
        // Arrange
        var connectionId = await SeedAsync();
        using var first = new CretFlowApplication(_directory).WithSyntheticProfiles();
        first.Start();
        using var second = SecondInstance();
        using var anonymous = new Browser(second);
        using var owner = new Browser(second);
        Assert.Equal(HttpStatusCode.NoContent, await owner.SignInAsync());
        owner.SendsAntiforgeryToken = false;

        // Act
        var withoutSession = await anonymous.StatusAsync(HttpMethod.Get, $"/api/connections/{connectionId}");
        var withoutToken = await owner.StatusAsync(HttpMethod.Patch, $"/api/connections/{connectionId}", new { label = "Fabrikam" });

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, withoutSession);
        Assert.Equal(HttpStatusCode.BadRequest, withoutToken);
    }

    // An instance whose own lease lapsed takes it with the first request that passes the session and anti-forgery
    // checks; the requests before, which do not, leave it lapsed.
    [Fact]
    public async Task Request_WithoutSessionOrAntiforgeryToken_MakesNoAttemptOnTheLease()
    {
        // Arrange
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));
        using var application = new CretFlowApplication(_directory).WithSyntheticProfiles().WithTimeProvider(clock).WithoutHostedService<InstanceLeaseService>();
        using var owner = await Browser.WithOwnerAsync(application);
        using var anonymous = new Browser(application);
        var lease = application.Services.GetRequiredService<InstanceLeaseHolder>();
        Assert.False(lease.IsHeld);

        // Act
        var withoutSession = await anonymous.StatusAsync(HttpMethod.Get, "/api/connections");
        using var redirectWithoutSession = await OAuthFlow.CallbackAsync(anonymous, "code=synthetic-authorization-code-1&state=synthetic-state-1");
        owner.SendsAntiforgeryToken = false;
        var withoutToken = await owner.StatusAsync(HttpMethod.Post, "/api/connections", ConnectionEndpointsTests.MicrosoftWeb("Contoso"));
        var heldAfterRefusals = lease.IsHeld;
        owner.SendsAntiforgeryToken = true;
        var withBoth = await owner.StatusAsync(HttpMethod.Get, "/api/connections");

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, withoutSession);
        Assert.Equal(CretFlowApplication.PublicUrl, redirectWithoutSession.Headers.Location?.AbsoluteUri);
        Assert.Equal(HttpStatusCode.BadRequest, withoutToken);
        Assert.False(heldAfterRefusals);
        Assert.Equal(HttpStatusCode.OK, withBoth);
        Assert.True(lease.IsHeld);
    }

    // An endpoint added under /api/connections without the group helper, or a redirect path without its check, fails.
    [Fact]
    public void RouteTable_EveryConnectionEndpointAndRedirectPath_HasTheGateAndNoOtherEndpointHasIt()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);

        // Act
        var endpoints = application.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

        // Assert
        var connectionEndpoints = endpoints.Where(IsUnderConnections).ToList();
        var redirects = endpoints.Where(endpoint => AuthorizationRoutes.CallbackPaths.Contains(endpoint.RoutePattern.RawText)).ToList();
        Assert.NotEmpty(connectionEndpoints);
        Assert.Equal(AuthorizationRoutes.CallbackPaths.Length, redirects.Count);
        Assert.All(connectionEndpoints, endpoint => Assert.True(
            endpoint.Metadata.GetMetadata<RequiresInstanceLease>() is { CheckedByHandler: false },
            $"{endpoint.RoutePattern.RawText} is not mapped through {nameof(ConnectionRoutes.MapConnectionsGroup)}."));
        Assert.All(redirects, endpoint => Assert.True(
            endpoint.Metadata.GetMetadata<RequiresInstanceLease>() is { CheckedByHandler: true },
            $"{endpoint.RoutePattern.RawText} does not check the instance lease."));
        Assert.All(
            endpoints.Except(connectionEndpoints).Except(redirects).Where(endpoint => !Flows.FlowsInstanceNotActiveTests.IsUnderFlows(endpoint)),
            endpoint => Assert.Null(endpoint.Metadata.GetMetadata<RequiresInstanceLease>()));
    }

    private static async Task AssertInstanceNotActiveAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("instanceNotActive", problem.GetProperty("reason").GetString());
        Assert.Equal("This CretFlow instance is not active.", problem.GetProperty("title").GetString());
    }

    private static bool IsUnderConnections(RouteEndpoint endpoint) =>
        endpoint.RoutePattern.RawText is { } pattern
        && (pattern == ConnectionRoutes.Prefix || pattern.StartsWith(ConnectionRoutes.Prefix + "/", StringComparison.Ordinal));

    private static List<RouteEndpoint> ConnectionEndpoints(CretFlowApplication application) =>
        [.. application.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(IsUnderConnections)];

    private static IReadOnlyList<string> Methods(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? throw new InvalidOperationException($"{endpoint.RoutePattern.RawText} has no method.");

    // The seeded connection and authorization, so that each request would change or call something without the gate.
    private static string SamplePath(RouteEndpoint endpoint, Guid connectionId, Guid authorizationId) =>
        "/" + string.Join('/', endpoint.RoutePattern.PathSegments.Select(segment => segment.Parts.Single() switch
        {
            RoutePatternLiteralPart literal => literal.Content,
            RoutePatternParameterPart { Name: "id" } => connectionId.ToString(),
            RoutePatternParameterPart { Name: "authorizationId" } => authorizationId.ToString(),
            var part => throw new InvalidOperationException($"No sample for {part} in {endpoint.RoutePattern.RawText}."),
        }));

    private static object? SampleBody(string method, string path) => (method, path) switch
    {
        ("GET" or "DELETE", _) => null,
        ("POST", ConnectionRoutes.Prefix) => ConnectionEndpointsTests.MicrosoftWeb("Fabrikam"),
        ("PATCH", _) => new { label = "Fabrikam" },
        ("PUT", _) when path.EndsWith("/secret", StringComparison.Ordinal) => new { secret = "synthetic-client-secret-7", secretExpiresOn = "2028-01-31" },
        ("PUT", _) when path.EndsWith("/target-calendar", StringComparison.Ordinal) => new { calendarId = "synthetic-calendar-1" },
        ("POST", _) when path.EndsWith("/authorization", StringComparison.Ordinal) => new { redirectChoice = "localhost" },
        ("POST", _) when path.EndsWith("/authorization/complete", StringComparison.Ordinal) => new { address = "https://cretflow.contoso.example/oauth/callback?code=synthetic-authorization-code-1&state=synthetic-state-1" },
        ("POST", _) when path.EndsWith("/calendars", StringComparison.Ordinal) => new { name = "Clients" },
        _ => new { },
    };

    private static List<CapturedLog> Warnings(CretFlowApplication application) =>
        [.. application.Logs.Entries.Where(entry => entry.Level == LogLevel.Warning)];

    // A Google connection that calls Google (owned calendars) with a pending authorization, and a connection set aside
    // with its attention item, so every table the requests could touch has rows.
    private async Task<(Guid ConnectionId, Guid AuthorizationId)> SeedEverythingAsync(FakeTokenEndpoint tokenEndpoint)
    {
        using var seeding = new CretFlowApplication(_directory).WithSyntheticProfiles().WithTokenEndpoint(tokenEndpoint);
        using var browser = await Browser.WithOwnerAsync(seeding);
        var connectionId = await ConnectionSeed.ConnectedAsync(seeding, "Contoso", "synthetic-refresh-token-1", "synthetic-client-secret-1", provider: ProviderKeys.Google);
        SqliteFile.Execute(_directory.DatabasePath, "UPDATE Connections SET CalendarAccess = 'Owned'");
        var setAsideId = await ConnectionSeed.ConnectedAsync(seeding, "Northwind Traders", "synthetic-refresh-token-2", "synthetic-client-secret-2");
        tokenEndpoint.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");
        Assert.IsType<AccessTokenResult.ReauthorizationRequired>(
            await seeding.Services.GetRequiredService<IAccessTokenSource>().GetAccessTokenAsync(setAsideId, TestContext.Current.CancellationToken));
        var started = await OAuthFlow.StartAsync(browser, connectionId, new { redirectChoice = "localhost" });
        Assert.Equal(1L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT COUNT(*) FROM AttentionItems"));
        return (connectionId, started.AuthorizationId);
    }

    private string Tables() =>
        string.Join('\n', WatchedTables.Select(table =>
        {
            using var connection = SqliteFile.Open(_directory.DatabasePath);
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM {table} ORDER BY 1";
            using var reader = command.ExecuteReader();
            var rows = new List<string> { table };
            while (reader.Read())
            {
                rows.Add(string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(index => reader.IsDBNull(index) ? "null" : reader.GetValue(index).ToString())));
            }

            return string.Join('\n', rows);
        }));

    private async Task<Guid> SeedAsync(string provider = ProviderKeys.Microsoft365)
    {
        using var seeding = new CretFlowApplication(_directory).WithSyntheticProfiles();
        using var browser = await Browser.WithOwnerAsync(seeding);
        return await ConnectionSeed.ConnectedAsync(seeding, "Contoso", "synthetic-refresh-token-1", "synthetic-client-secret-1", provider: provider);
    }

    private string OtherKeyRing()
    {
        var keys = Path.Combine(_directory.Root, "keys-other");
        Directory.CreateDirectory(keys);
        return keys;
    }

    private CretFlowApplication SecondInstance(string? keysDirectory = null)
    {
        var second = new CretFlowApplication(_directory).WithSyntheticProfiles();
        if (keysDirectory is not null)
        {
            second.WithSetting("CRETFLOW_KEYS_DIR", keysDirectory);
        }

        second.Start();
        return second;
    }

    private (string State, string? Reason, long Version) ConnectionRow(Guid connectionId)
    {
        using var connection = SqliteFile.Open(_directory.DatabasePath);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT State, Reason, Version FROM Connections WHERE Id = $id";
        command.Parameters.AddWithValue("$id", connectionId.ToString().ToUpperInvariant());
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetInt64(2));
    }
}

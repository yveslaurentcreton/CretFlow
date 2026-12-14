using System.Net;
using System.Text.Json;
using CretFlow.Api.Attention;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using CretFlow.Api.Tests.Runs;
using CretFlow.Connectors.Google.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.GoogleMirror;

// The connection pauses of S-046 over the whole mirror chain (REQ-010, REQ-011, REQ-048): a revoked grant pauses every
// flow of the connection with the connection's one attention item, nothing reaches the token endpoint or the provider
// for an hour, nothing of the flows changes, and after the owner's re-authorization through the sign-in the flows
// continue without a second mirror of any event.
public sealed class MirrorConnectionPauseTests
{
    private const string SecondRefreshToken = "synthetic-refresh-token-northwind";
    private const string SecondClientId = "client-of-northwind";
    private const string SecondSecret = "synthetic-client-secret-northwind";

    // REQ-010, every scenario, and REQ-048, first and third scenarios, for the target: two flows on one Google target.
    [Fact]
    public async Task TargetGrantRevoked_TwoFlows_BothPauseWithOneItemRequestNothingForAnHourAndContinueWithoutDuplicatesAfterReauthorization()
    {
        // Arrange: two flows into one calendar, each with a mirror of three events, the first with one in its retry set.
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        var firstFlow = world.FlowId;
        var secondFlow = await SecondFlowAsync(world);
        world.Graph.Add("Contoso review", MirrorWorld.NextWeek, TimeSpan.FromHours(1));
        world.Graph.Add("Fabrikam review", MirrorWorld.NextWeek.AddDays(1), TimeSpan.FromHours(1));
        await RunAsync(world, firstFlow, secondFlow);
        world.Graph.Add("Northwind planning", MirrorWorld.NextWeek.AddDays(2), TimeSpan.FromHours(1));
        world.Google.AnswerNext(HttpStatusCode.BadRequest, "{}");
        await RunAsync(world, firstFlow, secondFlow);
        Assert.Single(await world.World.RetryItemsAsync(firstFlow));
        var before = await StateAsync(world, firstFlow, secondFlow);

        // Act: the grant is revoked; the sources' tokens are still good.
        await AdvanceAsync(world, TimeSpan.FromMinutes(61));
        await SourceTokensAsync(world, world.SourceId);
        world.Tokens.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");
        world.Google.AcceptsToken = _ => false;
        var paused = await RunAsync(world, firstFlow, secondFlow);
        var pauseReasons = new[] { (await world.World.FlowAsync(firstFlow)).PauseReason, (await world.World.FlowAsync(secondFlow)).PauseReason };
        var openWhenPaused = await ItemsAsync(browser);
        var counts = (world.Tokens.RequestCount, world.Google.Requests.Count, world.Graph.Requests.Count);
        await AnHourOfChecksAsync(world);
        var countsAfterAnHour = (world.Tokens.RequestCount, world.Google.Requests.Count, world.Graph.Requests.Count);
        var afterAnHour = await StateAsync(world, firstFlow, secondFlow);
        await ReauthorizeAsync(world, browser, world.TargetId, "fabrikam", MirrorWorld.TargetClientId, MirrorWorld.TargetSecret, "localhost");
        world.Google.AcceptsToken = token => world.Tokens.IssuedAndReceivedValues.Contains(token);
        var openAfterReauthorization = await ItemsAsync(browser);
        var resolved = await ItemsAsync(browser, "resolved");
        await ResumeFlowsAsync(world);
        var resumed = await world.World.FlowAsync(firstFlow);
        var resumedAt = world.World.Clock.GetUtcNow().UtcDateTime;
        var continued = await RunAsync(world, firstFlow, secondFlow);

        // Assert: both paused for the target, the connection's one item offering "Re-authorize".
        Assert.All(paused, outcome => Assert.Equal(RunOutcome.Paused, outcome));
        Assert.All(pauseReasons, reason => Assert.Equal(PauseReason.TargetReauthorization, reason));

        var item = Assert.Single(openWhenPaused);
        Assert.Equal((AttentionKinds.ConnectionReauthorizationRequired, world.TargetId, AttentionActions.Reauthorize), (item.GetProperty("kind").GetString(), item.GetProperty("subject").GetProperty("id").GetGuid(), item.GetProperty("action").GetProperty("kind").GetString()));

        // An hour without a token request, a Google request or a Graph request; nothing of the flows changed.
        Assert.Equal(counts, countsAfterAnHour);
        Assert.Equal(before, afterAnHour);

        // The re-authorization resolves the item, and the flows run at once and continue without a duplicate.
        Assert.Empty(openAfterReauthorization);
        Assert.Contains(resolved, resolvedItem => resolvedItem.GetProperty("id").GetGuid() == item.GetProperty("id").GetGuid());
        Assert.Equal((FlowState.Active, (DateTime?)resumedAt), (resumed.State, resumed.NextDueAt));
        Assert.All(continued, outcome => Assert.Equal(RunOutcome.Succeeded, outcome));
        Assert.Equal(6, world.Visible.Count);
        Assert.All(world.Visible.GroupBy(mirror => (mirror.Tags[MirrorTags.FlowKey], mirror.Tags[MirrorTags.SourceKey])), mirrors => Assert.Single(mirrors));
        Assert.Empty(await world.World.RetryItemsAsync(firstFlow));
    }

    // REQ-010 and REQ-011 for the source: Graph refuses the token, the one fresh token is refused for good, and the flow
    // pauses for its source until the owner signs in again.
    [Fact]
    public async Task SourceGrantRevoked_PausesForTheSourceRequestsNothingForAnHourAndContinuesWithoutDuplicatesAfterReauthorization()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        world.Graph.Add("Contoso review", MirrorWorld.NextWeek, TimeSpan.FromHours(1));
        await world.RunExpectingAsync();
        var before = await StateAsync(world, world.FlowId);
        world.Graph.Add("Fabrikam review", MirrorWorld.NextWeek.AddDays(1), TimeSpan.FromHours(1));

        // Act
        world.Graph.AcceptsToken = _ => false;
        world.Tokens.AnswerNext(HttpStatusCode.BadRequest, "invalid_grant");
        await world.RunExpectingAsync(RunOutcome.Paused);
        var item = Assert.Single(await ItemsAsync(browser));
        var counts = (world.Tokens.RequestCount, world.Google.Requests.Count, world.Graph.Requests.Count);
        await AnHourOfChecksAsync(world);
        var countsAfterAnHour = (world.Tokens.RequestCount, world.Google.Requests.Count, world.Graph.Requests.Count);
        var afterAnHour = await StateAsync(world, world.FlowId);
        await ReauthorizeAsync(world, browser, world.SourceId, "contoso", MirrorWorld.SourceClientId, MirrorWorld.SourceSecret, "public");
        world.Graph.AcceptsToken = token => world.Tokens.IssuedAndReceivedValues.Contains(token);
        await ResumeFlowsAsync(world);
        await world.RunExpectingAsync();

        // Assert
        var flow = await world.World.FlowAsync(world.FlowId);
        Assert.Equal((FlowState.Active, (PauseReason?)null), (flow.State, flow.PauseReason));
        Assert.Equal((AttentionKinds.ConnectionReauthorizationRequired, world.SourceId), (item.GetProperty("kind").GetString(), item.GetProperty("subject").GetProperty("id").GetGuid()));
        Assert.Equal(counts, countsAfterAnHour);
        Assert.Equal(before, afterAnHour);
        Assert.Empty(await ItemsAsync(browser));
        Assert.Equal(2, world.Visible.Count);
        Assert.All(world.Visible.GroupBy(mirror => mirror.Tags[MirrorTags.SourceKey]), mirrors => Assert.Single(mirrors));
    }

    // REQ-014, third scenario, and REQ-048, second scenario, over the real action: a deleted calendar pauses with one item
    // naming the calendar and the connection; resumes against the still missing calendar keep that item and create nothing
    // elsewhere.
    [Fact]
    public async Task TargetCalendarDeleted_ResumedAgainAndAgain_KeepsOneItemNamingTheCalendarAndWritesNothingElsewhere()
    {
        // Arrange
        using var world = await MirrorWorld.StartAsync();
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        world.Google.Add("synthetic-calendar-other", "Contoso", "owner");
        world.Graph.Add("Contoso review", MirrorWorld.NextWeek, TimeSpan.FromHours(1));
        world.Google.Delete(MirrorWorld.CalendarId);

        // Act
        await world.RunExpectingAsync(RunOutcome.Paused);
        for (var resume = 0; resume < 5; resume++)
        {
            Assert.Equal(HttpStatusCode.NoContent, await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{world.FlowId}/resume"));
            await world.RunExpectingAsync(RunOutcome.Paused);
        }

        var items = await ItemsAsync(browser);

        // Assert
        var item = Assert.Single(items);
        Assert.Equal((AttentionKinds.FlowTargetCalendarMissing, world.FlowId), (item.GetProperty("kind").GetString(), item.GetProperty("subject").GetProperty("id").GetGuid()));
        var calendar = item.GetProperty("targetCalendar");
        Assert.Equal((FlowSeed.CalendarName, world.TargetId, "Fabrikam"), (calendar.GetProperty("name").GetString(), calendar.GetProperty("connectionId").GetGuid(), calendar.GetProperty("connectionLabel").GetString()));
        Assert.True(item.GetProperty("lastSeenAt").GetDateTime() > item.GetProperty("firstSeenAt").GetDateTime());
        Assert.Empty(world.Google.VisibleEvents("synthetic-calendar-other"));
        Assert.DoesNotContain(world.Google.Requests, request => request.Method != HttpMethod.Get && !request.Address.AbsolutePath.Contains(Uri.EscapeDataString(MirrorWorld.CalendarId), StringComparison.Ordinal));
    }

    private static async Task<Guid> SecondFlowAsync(MirrorWorld world)
    {
        world.Tokens.KnowRefreshToken(SecondRefreshToken, SecondClientId, SecondSecret, [SyntheticAuthorizationProfile.RequiredScope]);
        var sourceId = await ConnectionSeed.ConnectedAsync(world.World.Application, "Northwind", SecondRefreshToken, SecondSecret);
        var definition = FlowSeed.Definition(sourceId, world.TargetId);
        FlowSeed.NodeSettings(definition, "target")["calendarId"] = MirrorWorld.CalendarId;
        var flowId = await FlowSeed.FlowAsync(world.World.Application, definition, "Northwind mirror");
        await world.World.ChangeFlowAsync(flowId, flow => flow.Enable(world.World.Clock.GetUtcNow().UtcDateTime));
        return flowId;
    }

    // One run of each flow, in order; the outcome of each.
    private static async Task<List<RunOutcome>> RunAsync(MirrorWorld world, params Guid[] flowIds)
    {
        var outcomes = new List<RunOutcome>();
        foreach (var flowId in flowIds)
        {
            world.UseFlow(flowId);
            outcomes.Add(Assert.IsType<RunExecution.Finished>(await world.RunAsync()).Outcome);
        }

        return outcomes;
    }

    // The sources' tokens refreshed, so that the next token request is the target's.
    private static async Task SourceTokensAsync(MirrorWorld world, Guid sourceId)
    {
        var tokens = world.World.Application.Services.GetRequiredService<Connectors.Authorization.IAccessTokenSource>();
        await using var scope = world.World.Application.Services.CreateAsyncScope();
        var sources = await scope.ServiceProvider.GetRequiredService<CretFlowDbContext>().Connections.AsNoTracking()
            .Where(connection => connection.Provider == Connectors.Authorization.ProviderKeys.Microsoft365)
            .Select(connection => connection.Id)
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Contains(sourceId, sources);
        foreach (var id in sources)
        {
            Assert.IsType<Connectors.Authorization.AccessTokenResult.Issued>(await tokens.GetAccessTokenAsync(id, TestContext.Current.CancellationToken));
        }
    }

    private static async Task AdvanceAsync(MirrorWorld world, TimeSpan by)
    {
        world.World.Clock.Advance(by);
        await world.World.Application.Services.GetRequiredService<InstanceLeaseHolder>().TakeOrRenewAsync(TestContext.Current.CancellationToken);
    }

    // The scheduler's check every 5 minutes for an hour, with the lease renewed.
    private static async Task AnHourOfChecksAsync(MirrorWorld world)
    {
        for (var check = 0; check < 12; check++)
        {
            await AdvanceAsync(world, TimeSpan.FromMinutes(5));
            await world.World.TickAsync();
            await world.World.RunsEndedAsync();
        }
    }

    // What the scheduler's check does first; the runs are then made by the test, which moves the clock for the pacer.
    private static async Task ResumeFlowsAsync(MirrorWorld world)
    {
        await using var scope = world.World.Application.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ResumeFlowsForConnections>().ExecuteAsync(TestContext.Current.CancellationToken);
    }

    // The owner signs in again with the same account, through the sign-in and the redirect.
    private static async Task ReauthorizeAsync(MirrorWorld world, Browser browser, Guid connectionId, string label, string clientId, string secret, string redirectChoice)
    {
        world.Tokens.AccountKey = $"synthetic-account-of-{label}";
        world.Tokens.ExpectSecret(clientId, secret);
        var (authorization, redirect) = await OAuthFlow.AuthorizeAsync(browser, world.Tokens, connectionId, new { redirectChoice });
        redirect.Dispose();
        Assert.Equal("completed", (await OAuthFlow.OutcomeAsync(browser, connectionId, authorization.AuthorizationId)).GetProperty("status").GetString());
        Assert.Equal(ConnectionState.Connected, await world.World.ReadAsync(database => database.Connections.Where(connection => connection.Id == connectionId).Select(connection => connection.State).SingleAsync()));
    }

    private static async Task<List<JsonElement>> ItemsAsync(Browser browser, string state = "open") =>
        [.. (await FlowManagementSeed.GetAsync(browser, $"/api/attention?state={state}")).GetProperty("items").EnumerateArray()];

    // The flows' cursors, links and retry items as stored, every column.
    private static async Task<string> StateAsync(MirrorWorld world, params Guid[] flowIds)
    {
        var parts = new List<string>();
        foreach (var flowId in flowIds)
        {
            var flow = await world.World.FlowAsync(flowId);
            parts.Add(flow.CursorJson ?? "");
            parts.Add(flow.NextRebaselineAt?.ToString("O") ?? "");
            parts.AddRange((await world.World.LinksAsync(flowId)).OrderBy(link => link.SourceKey, StringComparer.Ordinal).Select(link => JsonSerializer.Serialize(link)));
            parts.AddRange((await world.World.RetryItemsAsync(flowId)).OrderBy(item => item.SourceKey, StringComparer.Ordinal).Select(item => JsonSerializer.Serialize(item)));
        }

        return string.Join('\n', parts);
    }
}

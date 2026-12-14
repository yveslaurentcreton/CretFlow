using System.Text.Json;
using System.Text.Json.Nodes;
using CretFlow.Api.Data;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using CretFlow.Api.Tests.Runs;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Microsoft365.Flows;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests.Microsoft365;

// The real Microsoft 365 trigger in the run world: the fake Graph and the fake token endpoint behind the application's
// own clients, a connected Microsoft 365 connection, and an active flow of the trigger, the pass-through processor and
// the recording action. The fakes and the clock outlive a restart, as a provider does.
internal sealed class TriggerWorld : IDisposable
{
    public const string ClientId = "client-of-contoso";
    public const string RefreshToken = "synthetic-refresh-token-seeded";
    public const string ClientSecret = "synthetic-client-secret-7";

    // The standard resilience handler's attempts for one Graph request: the first and three retries.
    public const int HandlerAttempts = 4;

    private TriggerWorld(FakeGraphCalendar graph, FakeTokenEndpoint tokens)
    {
        Graph = graph;
        Tokens = tokens;
        World = new RunWorld(application => application.WithTokenEndpoint(tokens).WithGraphCalendar(graph));
        graph.Clock = World.Clock;
        graph.AcceptsToken = token => tokens.IssuedAndReceivedValues.Contains(token);
    }

    public RunWorld World { get; }

    public FakeGraphCalendar Graph { get; }

    public FakeTokenEndpoint Tokens { get; }

    public Guid ConnectionId { get; private set; }

    public Guid FlowId { get; private set; }

    // 2026-12-10, the day of RunWorld.Start.
    public static DateTime Today => RunWorld.Start.UtcDateTime.Date;

    public SyntheticTarget Target => World.Target;

    public static async Task<TriggerWorld> StartAsync(int daysBack = 7, int daysAhead = 120)
    {
        var world = new TriggerWorld(new FakeGraphCalendar(), new FakeTokenEndpoint());
        world.ConnectionId = await ConnectionSeed.ConnectedAsync(world.World.Application, "Contoso", RefreshToken, ClientSecret);
        world.Tokens.KnowRefreshToken(RefreshToken, ClientId, ClientSecret, [SyntheticAuthorizationProfile.RequiredScope]);
        world.FlowId = await FlowSeed.FlowAsync(world.World.Application, Definition(world.ConnectionId, daysBack, daysAhead));
        await world.World.ChangeFlowAsync(world.FlowId, flow => flow.Enable(world.World.Clock.GetUtcNow().UtcDateTime));
        return world;
    }

    public static JsonObject Definition(Guid connectionId, int daysBack, int daysAhead) => new()
    {
        ["nodes"] = new JsonArray
        {
            FlowSeed.Node("source", Microsoft365CalendarChangesNodeType.TypeKey, connectionId, new JsonObject { ["daysBack"] = daysBack, ["daysAhead"] = daysAhead, ["intervalMinutes"] = 2 }, x: 0),
            FlowSeed.Node("shape", PassThroughProcessor.TypeKey, null, [], x: 240),
            FlowSeed.Node("target", RecordingAction.TypeKey, null, [], x: 480),
        },
        ["edges"] = new JsonArray
        {
            new JsonObject { ["from"] = "source", ["to"] = "shape" },
            new JsonObject { ["from"] = "shape", ["to"] = "target" },
        },
        ["settings"] = new JsonObject { ["guard"] = new JsonObject { ["minimum"] = 20, ["percent"] = 25 } },
    };

    public void Dispose() => World.Dispose();

    public Task<RunExecution> RunAsync(RunReason reason = RunReason.Schedule) => World.RunAsync(FlowId, reason);

    // A run that must finish as the given outcome; its record.
    public async Task<Run> RunExpectingAsync(RunOutcome outcome, RunReason reason = RunReason.Schedule)
    {
        var execution = Assert.IsType<RunExecution.Finished>(await RunAsync(reason));
        Assert.Equal(outcome, execution.Outcome);
        return (await World.RunsAsync(FlowId)).Single(run => run.Id == execution.RunId);
    }

    // The requests the action received while the given work ran.
    public async Task<IReadOnlyList<ApplyRequest>> ActionRequestsDuringAsync(Func<Task> work)
    {
        var before = Target.Requests.Count;
        await work();
        return [.. Target.Requests.Skip(before)];
    }

    // The Graph requests made while the given work ran.
    public async Task<IReadOnlyList<FakeGraphRequest>> GraphRequestsDuringAsync(Func<Task> work)
    {
        var before = Graph.Requests.Count;
        await work();
        return [.. Graph.Requests.Skip(before)];
    }

    // The clock moves on, as during a downtime; the lease is renewed, since its timer only ticks with the clock.
    public async Task AdvanceAsync(TimeSpan time)
    {
        World.Clock.Advance(time);
        await World.Application.Services.GetRequiredService<InstanceLeaseHolder>().TakeOrRenewAsync(TestContext.Current.CancellationToken);
    }

    public async Task<string?> CursorAsync() => (await World.FlowAsync(FlowId)).CursorJson;

    public async Task<string> DeltaLinkAsync()
    {
        using var cursor = JsonDocument.Parse((await CursorAsync())!);
        return cursor.RootElement.GetProperty("deltaLink").GetString()!;
    }

    public async Task<IReadOnlyList<string>> ActiveLinkKeysAsync(string? seriesId = null) =>
        [.. (await World.LinksAsync(FlowId)).Where(link => link.State == LinkState.Active && (seriesId is null || link.SeriesId == seriesId)).Select(link => link.SourceKey)];

    // A delta request that starts a round (a window, no token), as against one that follows a link.
    public static bool StartsRound(FakeGraphRequest request) =>
        request.Call == GraphCall.Delta && request.Address.Query.Contains("startDateTime", StringComparison.Ordinal);

    public static bool Follows(FakeGraphRequest request) =>
        request.Call == GraphCall.Delta && !StartsRound(request);
}

internal static class ApplyRequestExtensions
{
    public static bool IsRemoval(this ApplyRequest request) => request.Event is null;

    public static bool IsCreation(this ApplyRequest request) => request.Event is not null && request.Link is null;

    public static bool IsUpdate(this ApplyRequest request) => request.Event is not null && request.Link is not null;
}

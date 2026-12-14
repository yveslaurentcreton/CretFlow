using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using CretFlow.Api.Tests.Runs;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Google.Events;
using CretFlow.Connectors.Microsoft365;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests.GoogleMirror;

// The whole mirror chain in the run world: the real Microsoft 365 trigger against the fake Graph, the real shape, and
// the real Google mirror action against the fake Google calendar, with the fake token endpoint behind both
// connections. The fakes and the clock outlive a restart, as a provider does. A run keeps the fake clock moving while it
// runs, so that the write pacer and the throttling waits pass; the lease is renewed as the clock moves.
internal sealed class MirrorWorld : IDisposable
{
    public const string CalendarId = "synthetic-calendar-clients";
    public const string CalendarName = "Clients";
    public const string SourceClientId = "client-of-contoso";
    public const string TargetClientId = "client-of-fabrikam";
    // FlowSeed's values for its Microsoft 365 connection, which holds the scopes a flow's validation asks for.
    public const string SourceRefreshToken = "synthetic-refresh-token-1";
    public const string TargetRefreshToken = "synthetic-refresh-token-target";
    public const string SourceSecret = "synthetic-client-secret-1";
    public const string TargetSecret = "synthetic-client-secret-target";

    // How far the clock moves at each step while a run waits for anything but the pacer, and how often the lease is
    // renewed meanwhile.
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan RenewalInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaximumRunTime = TimeSpan.FromMinutes(3);

    private MirrorWorld(Func<CretFlowApplication, CretFlowApplication>? configure)
    {
        Graph = new FakeGraphCalendar();
        Google = new FakeGoogleCalendar();
        Tokens = new FakeTokenEndpoint();
        World = new RunWorld(application => (configure ?? (same => same))(application)
            .WithTokenEndpoint(Tokens)
            .WithGraphCalendar(Graph)
            .WithGoogleCalendar(Google)
            .WithServices(services => services.AddSingleton(provider => new GoogleWritePacer(PacerTime.Over(provider.GetRequiredService<TimeProvider>())))));
        Graph.Clock = World.Clock;
        Google.Clock = World.Clock;
        Graph.AcceptsToken = token => Tokens.IssuedAndReceivedValues.Contains(token);
        Google.AcceptsToken = token => Tokens.IssuedAndReceivedValues.Contains(token);
        Google.Add(CalendarId, CalendarName, "owner");
        Tokens.KnowRefreshToken(SourceRefreshToken, SourceClientId, SourceSecret, [Microsoft365Scopes.OfflineAccess, Microsoft365Scopes.OpenId, Microsoft365Scopes.CalendarsReadBasic]);
        Tokens.KnowRefreshToken(TargetRefreshToken, TargetClientId, TargetSecret, [SyntheticAuthorizationProfile.RequiredScope]);
    }

    public RunWorld World { get; }

    public FakeGraphCalendar Graph { get; }

    public FakeGoogleCalendar Google { get; }

    public FakeTokenEndpoint Tokens { get; }

    // The pacer's view of the clock, which tells when its next slot is due.
    public WatchedTime PacerTime { get; } = new();

    // False moves the clock only to the pacer's next slot: a test that measures the pacing exactly sets it, since a step
    // made while a write is on its way would make the write arrive later on the fake's clock than it was sent.
    public bool StepsWhileQuiet { get; set; } = true;

    public Guid SourceId { get; private set; }

    public Guid TargetId { get; private set; }

    public Guid FlowId { get; private set; }

    // 2026-12-10, the day of RunWorld.Start.
    public static DateTime Today => RunWorld.Start.UtcDateTime.Date;

    public static DateTime NextWeek => Today.AddDays(4).AddHours(10);

    // What Google shows the owner on the target calendar.
    public IReadOnlyList<FakeEvent> Visible => Google.VisibleEvents(CalendarId);

    // Two connected connections and nothing else; the test creates its flow. The source holds Calendars.ReadBasic.
    // configure adds settings or services to every application of the world.
    public static async Task<MirrorWorld> ConnectedAsync(Func<CretFlowApplication, CretFlowApplication>? configure = null)
    {
        var world = new MirrorWorld(configure);
        world.SourceId = await FlowSeed.Microsoft365Async(world.World.Application, "Contoso", Microsoft365Scopes.CalendarsReadBasic);
        world.TargetId = await ConnectionSeed.ConnectedAsync(world.World.Application, "Fabrikam", TargetRefreshToken, TargetSecret, provider: ProviderKeys.Google);
        return world;
    }

    // An active flow of the three mirror nodes with their defaults; change adjusts its definition first.
    public static async Task<MirrorWorld> StartAsync(Action<JsonObject>? change = null, Func<CretFlowApplication, CretFlowApplication>? configure = null)
    {
        var world = await ConnectedAsync(configure);
        var definition = FlowSeed.Definition(world.SourceId, world.TargetId);
        FlowSeed.NodeSettings(definition, "target")["calendarId"] = CalendarId;
        change?.Invoke(definition);
        world.FlowId = await FlowSeed.FlowAsync(world.World.Application, definition);
        await world.World.ChangeFlowAsync(world.FlowId, flow => flow.Enable(world.World.Clock.GetUtcNow().UtcDateTime));
        return world;
    }

    public void UseFlow(Guid flowId) => FlowId = flowId;

    // Every write of a full run carries sendUpdates=none and no attendees, every update If-Match: the fake's own check,
    // over every test of the world.
    public void Dispose()
    {
        var violations = Google.Violations;
        World.Dispose();
        Assert.Empty(violations);
    }

    public async Task<RunExecution> RunAsync(RunReason reason = RunReason.Schedule)
    {
        var running = World.RunAsync(FlowId, reason);
        var requests = -1;
        var renewedAt = World.Clock.GetUtcNow();
        var started = TimeProvider.System.GetTimestamp();
        while (await Task.WhenAny(running, Task.Delay(TimeSpan.FromMilliseconds(10), TestContext.Current.CancellationToken)) != running)
        {
            // A run that never ends fails its test instead of holding the whole test run.
            Assert.True(TimeProvider.System.GetElapsedTime(started) < MaximumRunTime, $"The run did not end within {MaximumRunTime}; the fake clock is at {World.Clock.GetUtcNow():O}, the pacer's next slot {PacerTime.NextDue:O}, {Google.Requests.Count} Google and {Graph.Requests.Count} Graph requests, hooks {string.Join(",", World.Hooks)}.");

            // The fake clock moves only when the test moves it. A write waiting for its pacer slot gets exactly that slot,
            // so it reaches the fake at the time it was sent. Any other wait, such as for throttling, passes a step at a
            // time, and only while no provider request came since the last look and no slot is pending.
            var now = Google.Requests.Count + Graph.Requests.Count;
            if (!PacerTime.AdvanceToNextDue(World.Clock) && now == requests && StepsWhileQuiet)
            {
                PacerTime.Advance(World.Clock, Step);
            }

            requests = now;
            if (World.Clock.GetUtcNow() - renewedAt >= RenewalInterval)
            {
                renewedAt = World.Clock.GetUtcNow();
                await World.Application.Services.GetRequiredService<InstanceLeaseHolder>().TakeOrRenewAsync(TestContext.Current.CancellationToken);
            }
        }

        return await running;
    }

    // A run that must finish as the given outcome; its record.
    public async Task<Run> RunExpectingAsync(RunOutcome outcome = RunOutcome.Succeeded)
    {
        var execution = Assert.IsType<RunExecution.Finished>(await RunAsync());
        Assert.Equal(outcome, execution.Outcome);
        return (await World.RunsAsync(FlowId)).Single(run => run.Id == execution.RunId);
    }

    // The requests Google received while the given work ran.
    public async Task<IReadOnlyList<CalendarRequest>> GoogleRequestsDuringAsync(Func<Task> work)
    {
        var before = Google.Requests.Count;
        await work();
        return [.. Google.Requests.Skip(before)];
    }

    public async Task<Link> LinkAsync(string sourceKey) => (await World.LinksAsync(FlowId)).Single(link => link.SourceKey == sourceKey);

    public Task<List<RunItem>> ItemsAsync(Run run) => World.ItemsAsync(run.Id);

    // The mirror of a source event of generation 0, as Google holds it.
    public FakeEvent? MirrorOf(string sourceKey, int generation = 0) => Google.Event(CalendarId, MirrorEventId.For(FlowId, sourceKey, generation));

    public Task ChangeFlowAsync(Action<Flow> change) => World.ChangeFlowAsync(FlowId, change);

    // The methods of Google requests in order, such as POST, GET, PUT for an insert that met an existing event.
    public static IReadOnlyList<string> Methods(IEnumerable<CalendarRequest> requests) =>
        [.. requests.Select(request => request.Method.Method)];

    // The requests without the lists of the target check (S-048), which follows every snapshot, the first run's
    // included.
    public static IReadOnlyList<CalendarRequest> WithoutLists(IEnumerable<CalendarRequest> requests) =>
        [.. requests.Where(request => request.Method != HttpMethod.Get || !request.Address.AbsolutePath.EndsWith("/events", StringComparison.Ordinal))];
}

// A clock that passes everything to the clock it watches and keeps the due time of every timer made through it that
// has neither fired nor been disposed. Making a timer and moving the clock hold one lock, so a due time it keeps is
// exactly the one the watched clock fires at: moved in between, the timer would be due later than kept, and a move to
// the kept time would leave it waiting.
internal sealed class WatchedTime : TimeProvider
{
    private readonly ConcurrentDictionary<object, DateTimeOffset> _pending = new();
    private readonly Lock _gate = new();
    private TimeProvider _inner = System;

    public DateTimeOffset? NextDue => _pending.IsEmpty ? null : _pending.Values.Min();

    public override long TimestampFrequency => _inner.TimestampFrequency;

    public override TimeZoneInfo LocalTimeZone => _inner.LocalTimeZone;

    // The same watcher over every application of a world: each one's clock is the world's fake clock.
    public WatchedTime Over(TimeProvider inner)
    {
        _inner = inner;
        return this;
    }

    // Moves the clock to the earliest due time kept, which fires that timer; false when none is pending.
    public bool AdvanceToNextDue(FakeTimeProvider clock)
    {
        lock (_gate)
        {
            if (NextDue is not { } due)
            {
                return false;
            }

            var gap = due - clock.GetUtcNow();
            clock.Advance(gap > TimeSpan.Zero ? gap : TimeSpan.Zero);
            return true;
        }
    }

    public void Advance(FakeTimeProvider clock, TimeSpan step)
    {
        lock (_gate)
        {
            clock.Advance(step);
        }
    }

    public override DateTimeOffset GetUtcNow() => _inner.GetUtcNow();

    public override long GetTimestamp() => _inner.GetTimestamp();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var key = new object();
        lock (_gate)
        {
            _pending[key] = _inner.GetUtcNow() + dueTime;
            var timer = _inner.CreateTimer(
                value =>
                {
                    _pending.TryRemove(key, out _);
                    callback(value);
                },
                state,
                dueTime,
                period);
            return new Watched(timer, () => _pending.TryRemove(key, out _));
        }
    }

    private sealed class Watched(ITimer timer, Action forget) : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => timer.Change(dueTime, period);

        public void Dispose()
        {
            forget();
            timer.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            forget();
            return timer.DisposeAsync();
        }
    }
}

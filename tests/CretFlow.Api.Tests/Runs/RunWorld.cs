using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests.Runs;

// One test's application with the synthetic nodes, a fake clock and the run hooks, and what it needs to run a flow and
// read what the run stored. The source, the target, the clock and the hooks are the fake provider objects: a restart
// on a copy of the data directory keeps them. No periodic service runs except the lease's, whose timer only ticks when
// the test moves the clock, and those the test names (keepPeriodic, such as the scheduler); tests of the scheduler
// otherwise check for due flows themselves (TickAsync).
internal sealed class RunWorld : IDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    private readonly List<TestDirectory> _directories = [];
    private readonly ConcurrentQueue<RunHook> _hooks = new();
    private readonly Func<CretFlowApplication, CretFlowApplication> _configure;
    private readonly Type[] _keepPeriodic;

    // configure adds what a test's real nodes need, such as a provider's fake, to every application of the world;
    // keepPeriodic names periodic services that run beside the lease's, on the fake clock (the scheduler, for one).
    public RunWorld(Func<CretFlowApplication, CretFlowApplication>? configure = null, params Type[] keepPeriodic)
    {
        _configure = configure ?? (application => application);
        _keepPeriodic = keepPeriodic;
        Directory = new TestDirectory();
        _directories.Add(Directory);
        Application = StartApplication(Directory);
    }

    public TestDirectory Directory { get; private set; }

    public CretFlowApplication Application { get; private set; }

    public FakeTimeProvider Clock { get; } = new(Start);

    public SyntheticSource Source { get; } = new();

    public SyntheticTarget Target { get; } = new();

    // Every hook the runs passed, in order.
    public IReadOnlyList<RunHook> Hooks => [.. _hooks];

    // Called at every hook after it is recorded, with the services of the application whose run passed it.
    public Func<RunHook, IServiceProvider, Task>? AtHook { get; set; }

    // Called after every read of a flow through IFlowRepository, for a test that saves the flow between a read and the
    // save that follows it, as the owner may.
    public Func<Task>? AfterFlowRead { get; set; }

    public void Dispose()
    {
        Application.Dispose();
        foreach (var directory in _directories)
        {
            directory.Dispose();
        }
    }

    // A process kill: the application stops without any further write, and a new one starts on the data directory as
    // the kill left it, once the dead instance's lease has expired.
    public void RestartOn(TestDirectory copy)
    {
        Application.Dispose();
        _directories.Add(copy);
        Directory = copy;
        Clock.Advance(InstanceLeaseHolder.Duration + TimeSpan.FromSeconds(1));
        Application = StartApplication(copy);
    }

    // A stop and a start of the application on the same data directory, after a downtime.
    public void Restart(TimeSpan downtime)
    {
        Application.Dispose();
        Clock.Advance(downtime);
        Application = StartApplication(Directory);
    }

    public CretFlowApplication StartApplication(TestDirectory directory)
    {
        var application = _configure(new CretFlowApplication(directory))
            .WithSyntheticProfiles()
            .WithTimeProvider(Clock)
            .WithoutPeriodicServices([typeof(InstanceLeaseService), .. _keepPeriodic])
            .WithServices(services =>
            {
                services.AddSingleton(Source);
                services.AddSingleton(Target);
                services.AddScoped<INodeType, ScriptedTrigger>();
                services.AddScoped<INodeType, PassThroughProcessor>();
                services.AddScoped<INodeType, RecordingAction>();
                services.AddSingleton<IRunHooks>(provider => new Relay(this, provider));
                services.AddScoped<IFlowRepository>(provider => new ObservedFlows(this, new FlowRepository(provider.GetRequiredService<CretFlowDbContext>())));
            });
        application.Start();
        return application;
    }

    // The synthetic chain: trigger "source", processor "shape", action "target".
    public static JsonObject Definition(JsonObject? triggerSettings = null) => new()
    {
        ["nodes"] = new JsonArray
        {
            FlowSeed.Node("source", ScriptedTrigger.TypeKey, null, triggerSettings ?? [], x: 0),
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

    public async Task<Guid> ActiveFlowAsync(string name = "Contoso mirror")
    {
        var flowId = await FlowSeed.FlowAsync(Application, Definition(), name);
        await ChangeFlowAsync(flowId, flow => flow.Enable(Clock.GetUtcNow().UtcDateTime));
        return flowId;
    }

    public async Task ChangeFlowAsync(Guid flowId, Action<Flow> change, Action<IFlowRepository, Flow>? store = null)
    {
        await using var scope = Application.Services.CreateAsyncScope();
        var flows = scope.ServiceProvider.GetRequiredService<IFlowRepository>();
        var flow = await flows.FindAsync(flowId, CancellationToken.None);
        change(flow!);
        store?.Invoke(flows, flow!);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(CancellationToken.None);
    }

    public Task<RunExecution> RunAsync(Guid flowId, RunReason reason = RunReason.Schedule) => RunUntilStoppedAsync(flowId, reason, TestContext.Current.CancellationToken);

    // A run whose caller stops it with the token, as the scheduler does with the application's stopping token. The
    // clock moves on by a second afterwards, as a real one would between two runs.
    public async Task<RunExecution> RunUntilStoppedAsync(Guid flowId, RunReason reason, CancellationToken stopping)
    {
        await using var scope = Application.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<ExecuteRun>().ExecuteAsync(flowId, reason, stopping);
        Clock.Advance(TimeSpan.FromSeconds(1));
        return result;
    }

    // One check for due flows, as the scheduler makes every 5 seconds, on the given application or this world's.
    public async Task TickAsync(CretFlowApplication? application = null)
    {
        await using var scope = (application ?? Application).Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ScheduleDueFlows>().ExecuteAsync(TestContext.Current.CancellationToken);
    }

    // Moves the clock by the scheduler's period and checks for due flows, as often as asked.
    public async Task TicksAsync(int count, CretFlowApplication? application = null)
    {
        for (var tick = 0; tick < count; tick++)
        {
            Clock.Advance(FlowScheduler.Period);
            await TickAsync(application);
        }
    }

    public RunSlots Slots => Application.Services.GetRequiredService<RunSlots>();

    // Waits until every run the slots started has ended.
    public Task RunsEndedAsync() => Slots.WaitForRunsAsync(TestContext.Current.CancellationToken);

    public async Task<T> ReadAsync<T>(Func<CretFlowDbContext, Task<T>> read)
    {
        await using var scope = Application.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<CretFlowDbContext>());
    }

    public Task<Flow> FlowAsync(Guid flowId) => ReadAsync(database => database.Flows.AsNoTracking().SingleAsync(flow => flow.Id == flowId));

    public Task<List<Link>> LinksAsync(Guid flowId) =>
        ReadAsync(database => database.Links.AsNoTracking().Where(link => link.FlowId == flowId).OrderBy(link => link.SourceKey).ToListAsync());

    public Task<List<Run>> RunsAsync(Guid flowId) =>
        ReadAsync(database => database.Runs.AsNoTracking().Where(run => run.FlowId == flowId).OrderBy(run => run.StartedAt).ToListAsync());

    public Task<List<RunItem>> ItemsAsync(Guid runId) =>
        ReadAsync(database => database.RunItems.AsNoTracking().Include(item => item.Fields).Where(item => item.RunId == runId).OrderBy(item => item.Position).ToListAsync());

    public Task<List<RunNode>> NodesAsync(Guid runId) =>
        ReadAsync(database => database.RunNodes.AsNoTracking().Where(node => node.RunId == runId).OrderBy(node => node.Position).ToListAsync());

    public Task<List<RetryItem>> RetryItemsAsync(Guid flowId) =>
        ReadAsync(database => database.RetryItems.AsNoTracking().Where(item => item.FlowId == flowId).ToListAsync());

    public static DateTime At(int day, int hour, int minute = 0) => new(2026, 12, day, hour, minute, 0, DateTimeKind.Utc);

    private sealed class ObservedFlows(RunWorld world, FlowRepository flows) : IFlowRepository
    {
        public async Task<Flow?> FindAsync(Guid id, CancellationToken cancellationToken)
        {
            var flow = await flows.FindAsync(id, cancellationToken);
            if (world.AfterFlowRead is { } afterFlowRead)
            {
                await afterFlowRead();
            }

            return flow;
        }

        public Task<IReadOnlyList<FlowVersion>> ListVersionsAsync(Guid flowId, CancellationToken cancellationToken) => flows.ListVersionsAsync(flowId, cancellationToken);

        public void Add(Flow flow) => flows.Add(flow);

        public void AddVersion(FlowVersion version) => flows.AddVersion(version);

        public void MarkChanged(Flow flow) => flows.MarkChanged(flow);
    }

    private sealed class Relay(RunWorld world, IServiceProvider services) : IRunHooks
    {
        public async Task AtAsync(RunHook hook, Guid flowId, CancellationToken cancellationToken)
        {
            world._hooks.Enqueue(hook);
            if (world.AtHook is { } atHook)
            {
                await atHook(hook, services);
            }
        }
    }
}

// The run a finished or interrupted execution recorded.
internal static class RunExecutionExtensions
{
    public static Guid RunId(this RunExecution execution) => execution switch
    {
        RunExecution.Finished finished => finished.RunId,
        RunExecution.Interrupted interrupted => interrupted.RunId,
        _ => throw new InvalidOperationException($"{execution} started no run."),
    };
}

using System.Data.Common;
using System.Globalization;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace CretFlow.Api.Tests.Runs;

// The scheduler: enabled flows run on their interval with jitter, one run per flow and at most four at once, only on the
// instance that holds the lease (REQ-043, REQ-044, REQ-017, REQ-025). The tests check for due flows themselves, one
// check per 5 seconds of the fake clock, as the scheduler's timer does.
public sealed class SchedulerTests : IDisposable
{
    private readonly RunWorld _world = new();

    public void Dispose() => _world.Dispose();

    // REQ-043, first scenario. A check every 5 seconds starts a due flow up to 5 seconds after its due time.
    [Fact]
    public async Task Schedule_TwoMinuteIntervalOverTwoHundredRuns_StartsEachRunNinetyToHundredFiftySecondsAfterTheLastEnded()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        var reads = 0;
        _world.Source.DuringRead = _ =>
        {
            // Each run takes a few seconds of its own.
            _world.Clock.Advance(TimeSpan.FromSeconds(Interlocked.Increment(ref reads) % 7));
            return Task.CompletedTask;
        };

        // Act
        await _world.TickAsync();
        var until = RunWorld.Start + TimeSpan.FromHours(10);
        while (Volatile.Read(ref reads) < 200 && _world.Clock.GetUtcNow() < until)
        {
            await _world.RunsEndedAsync();
            await _world.TicksAsync(1);
        }

        await _world.RunsEndedAsync();

        // Assert
        var runs = await _world.RunsAsync(flowId);
        Assert.Equal(200, runs.Count);
        Assert.All(runs, run => Assert.Equal(RunOutcome.Succeeded, run.Outcome));
        var gaps = runs.Zip(runs.Skip(1), (earlier, later) => later.StartedAt - earlier.StartedAt - earlier.Duration!.Value).ToList();
        Assert.All(gaps, gap => Assert.InRange(gap, TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(150) + FlowScheduler.Period));
        Assert.True(gaps.Min() < TimeSpan.FromSeconds(100), $"The shortest gap is {gaps.Min()}: no jitter towards earlier.");
        Assert.True(gaps.Max() > TimeSpan.FromSeconds(140), $"The longest gap is {gaps.Max()}: no jitter towards later.");
        var flow = await _world.FlowAsync(flowId);
        Assert.InRange(flow.NextDueAt!.Value - flow.LastRunAt!.Value, TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(150));
    }

    // REQ-043, second scenario.
    [Fact]
    public async Task Schedule_RestartAfterADowntimeOfTenIntervals_RunsEachDueFlowOnce()
    {
        // Arrange
        var contoso = await _world.ActiveFlowAsync("Contoso mirror");
        var fabrikam = await _world.ActiveFlowAsync("Fabrikam mirror");
        await _world.TickAsync();
        await _world.RunsEndedAsync();
        Assert.Equal(2, _world.Source.Reads.Count);

        // Act
        _world.Restart(TimeSpan.FromMinutes(20));
        await _world.TickAsync();
        await _world.RunsEndedAsync();
        await _world.TicksAsync(17);
        await _world.RunsEndedAsync();

        // Assert
        Assert.Equal(4, _world.Source.Reads.Count);
        Assert.Equal(2, (await _world.RunsAsync(contoso)).Count);
        Assert.Equal(2, (await _world.RunsAsync(fabrikam)).Count);
    }

    // REQ-025, second scenario, the scheduling half.
    [Fact]
    public async Task Schedule_RestartAfterThreeDays_StartsEachFlowWithARebaselineFromItsStoredCursor()
    {
        // Arrange
        var contoso = await _world.ActiveFlowAsync("Contoso mirror");
        var fabrikam = await _world.ActiveFlowAsync("Fabrikam mirror");
        _world.Source.Snapshot(null, "cursor-1", SnapshotReason.NoCursor, SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));
        await _world.TickAsync();
        await _world.RunsEndedAsync();
        var rebaselineDue = (await _world.FlowAsync(contoso)).NextRebaselineAt!.Value;
        Assert.InRange(rebaselineDue - RunWorld.Start.UtcDateTime, TimeSpan.FromHours(22), TimeSpan.FromHours(26));

        // Act
        _world.Restart(TimeSpan.FromDays(3));
        await _world.TickAsync();
        await _world.RunsEndedAsync();

        // Assert
        var reads = _world.Source.Reads.Skip(2).ToList();
        Assert.Equal(2, reads.Count);
        Assert.All(reads, read => Assert.Equal(("cursor-1", ReadMode.Rebaseline), (read.CursorJson, read.ReadMode)));
        Assert.Equal(2, (await _world.RunsAsync(contoso)).Count);
        Assert.Equal(2, (await _world.RunsAsync(fabrikam)).Count);
    }

    // REQ-043, third scenario.
    [Fact]
    public async Task Schedule_RunHeldForFiveMinutes_StartsNoSecondRunOfThatFlow()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _world.Source.DuringRead = _ => held.Task;
        await _world.TickAsync();
        await Eventually.WaitUntilAsync("the first run's read", () => _world.Source.Reads.Count == 1);

        // Act
        await _world.TicksAsync(60);
        var duringTheRun = _world.Source.Reads.Count;
        held.SetResult();
        await _world.RunsEndedAsync();

        // Assert
        Assert.Equal(1, duringTheRun);
        var run = Assert.Single(await _world.RunsAsync(flowId));
        Assert.Equal(TimeSpan.FromMinutes(5), run.Duration);
    }

    [Fact]
    public async Task Schedule_SixDueFlows_RunsFourAtOnceAndStartsTheOtherTwoWhenSlotsFree()
    {
        // Arrange
        var flows = new List<Guid>();
        for (var number = 1; number <= 6; number++)
        {
            flows.Add(await _world.ActiveFlowAsync($"Contoso mirror {number}"));
        }

        using var gate = new SemaphoreSlim(0);
        var reading = 0;
        var mostAtOnce = 0;
        _world.Source.DuringRead = async _ =>
        {
            var now = Interlocked.Increment(ref reading);
            InterlockedMax(ref mostAtOnce, now);
            await gate.WaitAsync(TestContext.Current.CancellationToken);
            Interlocked.Decrement(ref reading);
        };

        // Act
        await _world.TickAsync();
        await Eventually.WaitUntilAsync("four runs reading", () => Volatile.Read(ref reading) == 4);
        await _world.TicksAsync(2);
        var whileFull = (_world.Slots.Running, _world.Source.Reads.Count);
        gate.Release();
        await Eventually.WaitUntilAsync("a slot to free", () => _world.Slots.Running == 3);
        await _world.TicksAsync(1);
        await Eventually.WaitUntilAsync("the fifth run reading", () => _world.Source.Reads.Count == 5);
        var afterOneEnded = _world.Slots.Running;
        gate.Release(2);
        await Eventually.WaitUntilAsync("two more slots to free", () => _world.Slots.Running == 2);
        await _world.TicksAsync(1);
        gate.Release(10);
        await _world.RunsEndedAsync();

        // Assert
        Assert.Equal((4, 4), whileFull);
        Assert.Equal(4, afterOneEnded);
        Assert.Equal(4, mostAtOnce);
        foreach (var flowId in flows)
        {
            Assert.Single(await _world.RunsAsync(flowId));
        }
    }

    // REQ-044, first and third scenarios, the flows half. The first application is killed just after a renewal: it stops
    // without releasing its lease, which expires InstanceLeaseHolder.Duration (2 minutes) later. The time is measured
    // from that expiry, not from the kill. A waiting instance tries to take the lease every RenewalInterval (30 seconds)
    // and the scheduler checks every Period (5 seconds), so the first run starts at most 35 seconds after the expiry, and
    // at most 2 minutes 35 seconds after a kill. The test allows one check more, since the fake clock does not wait for
    // the lease's write, which runs on a thread of its own.
    [Fact]
    public async Task Schedule_SecondApplicationWithoutTheLease_StartsNoRunUntilTheFirstsLeaseExpiresThenRunsFromTheStoredCursorWithinFortySecondsOfTheExpiry()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));
        _world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert("event-2", "Fabrikam review", RunWorld.At(14, 12)));
        await _world.TickAsync();
        await _world.RunsEndedAsync();
        using var second = _world.StartApplication(_world.Directory);
        var secondLease = second.Services.GetRequiredService<InstanceLeaseHolder>();
        Assert.False(secondLease.IsHeld);

        // Act: the flow is due again while the first application holds the lease.
        await _world.TicksAsync(36, second);
        var readsWhileTheFirstHolds = _world.Source.Reads.Count;
        _world.Application.Dispose();
        var killedAt = _world.Clock.GetUtcNow().UtcDateTime;
        var expiresAt = killedAt + InstanceLeaseHolder.Duration;
        SqliteFile.Execute(_world.Directory.DatabasePath, $"UPDATE InstanceLease SET Holder = 'killed-instance', ExpiresAtUtc = '{expiresAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}'");
        DateTime? readAt = null;
        _world.Source.DuringRead = _ =>
        {
            readAt ??= _world.Clock.GetUtcNow().UtcDateTime;
            return Task.CompletedTask;
        };
        var secondSlots = second.Services.GetRequiredService<RunSlots>();
        while (_world.Clock.GetUtcNow().UtcDateTime < expiresAt + InstanceLeaseHolder.RenewalInterval)
        {
            await _world.TicksAsync(1, second);
            await secondSlots.WaitForRunsAsync(TestContext.Current.CancellationToken);
        }

        // The lease's timer has ticked since the expiry; its renewal works on its own thread.
        await Eventually.WaitUntilAsync("the second application to take the lease", () => secondLease.IsHeld);
        await _world.TicksAsync(1, second);
        await secondSlots.WaitForRunsAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(1, readsWhileTheFirstHolds);
        Assert.NotNull(readAt);
        Assert.InRange(readAt.Value, expiresAt, expiresAt + InstanceLeaseHolder.RenewalInterval + (2 * FlowScheduler.Period));
        Assert.Equal("cursor-1", _world.Source.Reads[1].CursorJson);
        await using var scope = second.Services.CreateAsyncScope();
        var flow = await scope.ServiceProvider.GetRequiredService<IFlowRepository>().FindAsync(flowId, TestContext.Current.CancellationToken);
        Assert.Equal("cursor-2", flow!.CursorJson);
    }

    // Decided after the review of S-044: a trigger read that throws is a failed run, not an exception.
    [Fact]
    public async Task Schedule_TriggerReadThrows_RecordsAFailedRunWithTheTypeLeavesTheCursorAndLogsTheTypeOnly()
    {
        // Arrange
        const string Message = "Cannot read the Contoso board meeting";
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));
        await _world.RunAsync(flowId);
        _world.Source.DuringRead = _ => throw new InvalidOperationException(Message);

        // Act
        var direct = await Record.ExceptionAsync(() => _world.RunAsync(flowId));
        await _world.TicksAsync(30);
        await _world.RunsEndedAsync();

        // Assert
        Assert.Null(direct);
        var runs = await _world.RunsAsync(flowId);
        Assert.Equal(3, runs.Count);
        Assert.All(runs.Skip(1), run => Assert.Equal((RunOutcome.Failed, "read.InvalidOperationException"), (run.Outcome, run.Note)));
        var trigger = (await _world.NodesAsync(runs[2].Id))[0];
        Assert.Equal(RunOutcome.Failed, trigger.Outcome);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal("cursor-1", flow.CursorJson);
        Assert.NotNull(flow.NextDueAt);
        var entries = _world.Application.Logs.Entries;
        Assert.Contains(entries, entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Warning && entry.Message.Contains(nameof(InvalidOperationException), StringComparison.Ordinal));
        Assert.DoesNotContain(entries, entry => entry.Message.Contains(Message, StringComparison.Ordinal));
        Assert.DoesNotContain(entries, entry => entry.Exception is InvalidOperationException);
    }

    // Decided after the review of S-044: a definition saved during a run sets the next due time.
    [Fact]
    public async Task Schedule_DefinitionWithANewIntervalSavedDuringARun_TakesTheNextDueTimeFromTheNewInterval()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.DuringRead = async _ =>
        {
            _world.Source.DuringRead = null;
            await _world.ChangeFlowAsync(
                flowId,
                _ => { },
                (flows, flow) => flows.AddVersion(flow.SaveDefinition(FlowDefinition.FromJson(RunWorld.Definition(new() { ["intervalMinutes"] = 10 }).ToJsonString()), _world.Clock.GetUtcNow().UtcDateTime)!));
        };

        // Act
        await _world.TickAsync();
        await _world.RunsEndedAsync();

        // Assert
        var run = Assert.Single(await _world.RunsAsync(flowId));
        Assert.Equal(1, run.FlowVersion);
        var flow = await _world.FlowAsync(flowId);
        Assert.Equal(2, flow.DefinitionVersion);
        Assert.InRange(flow.NextDueAt!.Value - flow.LastRunAt!.Value, TimeSpan.FromMinutes(7.5), TimeSpan.FromMinutes(12.5));
    }

    // REQ-017, first and second scenarios, the scheduling half.
    [Fact]
    public async Task Schedule_DisabledFlow_StartsNoRunAndEnabledAgainReadsFromTheStoredCursor()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)));
        await _world.TickAsync();
        await _world.RunsEndedAsync();
        await _world.ChangeFlowAsync(flowId, flow => flow.Disable());

        // Act
        await _world.TicksAsync(120);
        await _world.RunsEndedAsync();
        var readsWhileDisabled = _world.Source.Reads.Count;
        await _world.ChangeFlowAsync(flowId, flow => flow.Enable(_world.Clock.GetUtcNow().UtcDateTime));
        await _world.TickAsync();
        await _world.RunsEndedAsync();

        // Assert
        Assert.Equal(1, readsWhileDisabled);
        Assert.Equal(2, _world.Source.Reads.Count);
        Assert.Equal(("cursor-1", ReadMode.Ordinary), (_world.Source.Reads[1].CursorJson, _world.Source.Reads[1].ReadMode));
        Assert.Single(_world.Target.Requests);
    }

    [Fact]
    public async Task Schedule_WithoutTheLease_StartsNoRun()
    {
        // Arrange
        await _world.ActiveFlowAsync();
        using var second = _world.StartApplication(_world.Directory);

        // Act
        await _world.TicksAsync(3, second);
        await second.Services.GetRequiredService<RunSlots>().WaitForRunsAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(_world.Source.Reads);
    }

    // REQ-044: an instance that loses its lease to another (its renewal finds another holder) starts no new run.
    [Fact]
    public async Task Schedule_LeaseLostToAnotherInstance_StartsNoNewRun()
    {
        // Arrange
        await _world.ActiveFlowAsync();
        await _world.TickAsync();
        await _world.RunsEndedAsync();
        var lease = _world.Application.Services.GetRequiredService<InstanceLeaseHolder>();
        var takenUntil = _world.Clock.GetUtcNow().UtcDateTime + TimeSpan.FromHours(1);
        SqliteFile.Execute(_world.Directory.DatabasePath, $"UPDATE InstanceLease SET Holder = 'other-instance', ExpiresAtUtc = '{takenUntil.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}'");
        _world.Clock.Advance(InstanceLeaseHolder.RenewalInterval);
        await Eventually.WaitUntilAsync("the renewal to find the other holder", () => !lease.IsHeld);

        // Act: the flow falls due again, and again.
        await _world.TicksAsync(60);
        await _world.RunsEndedAsync();

        // Assert
        Assert.Single(_world.Source.Reads);
    }

    // More due flows than slots: the flow due longest gets a slot first, a flow that never ran before all of them, so a
    // flow that keeps finding the slots full is not passed over for ever.
    [Fact]
    public async Task Schedule_MoreDueFlowsThanSlots_StartsTheFlowsDueLongestFirst()
    {
        // Arrange: the flow created first is due last, so the order of the table is not the order of the due times.
        var now = _world.Clock.GetUtcNow().UtcDateTime;
        var dueLast = await DueFlowAsync("Contoso mirror", now.AddSeconds(-10));
        var dueEarlier = new[]
        {
            await DueFlowAsync("Fabrikam mirror", now.AddSeconds(-40)),
            await DueFlowAsync("Northwind Traders mirror", now.AddSeconds(-30)),
            await DueFlowAsync("Contoso review", now.AddSeconds(-20)),
            await _world.ActiveFlowAsync("Fabrikam review"),
        };
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _world.Source.DuringRead = _ => held.Task;

        // Act
        await _world.TickAsync();
        await Eventually.WaitUntilAsync("four runs reading", () => _world.Source.Reads.Count == RunSlots.Capacity);
        var progress = _world.Application.Services.GetRequiredService<RunProgress>();
        var active = (Last: progress.IsActive(dueLast), Earlier: dueEarlier.Count(progress.IsActive));
        held.SetResult();
        await _world.RunsEndedAsync();

        // Assert
        Assert.Equal((false, 4), active);
    }

    // A run that ends between the check's read of the due flows and the start it hands to the slots must not start
    // again at once: the check read the due time from before that run's end.
    [Fact]
    public async Task Schedule_RunEndsBetweenTheCheckAndItsStart_StartsNoSecondRunOfThatFlow()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _world.Source.DuringRead = _ => held.Task;
        await _world.TickAsync();
        await Eventually.WaitUntilAsync("the first run's read", () => _world.Source.Reads.Count == 1);
        var services = _world.Application.Services;
        var interceptor = new AfterQuery(async () =>
        {
            // The due flows are read; the run under way now ends and records its next due time.
            held.SetResult();
            await _world.RunsEndedAsync();
        });
        var options = new DbContextOptionsBuilder<CretFlowDbContext>()
            .UseSqlite(services.GetRequiredService<IOptions<DataOptions>>().Value.ConnectionString())
            .AddInterceptors(interceptor)
            .Options;
        await using var database = new CretFlowDbContext(options);
        await using var scope = services.CreateAsyncScope();
        var check = new ScheduleDueFlows(database, services.GetRequiredService<InstanceLeaseHolder>(), _world.Slots, _world.Clock, scope.ServiceProvider.GetRequiredService<ResumeFlowsForConnections>());

        // Act
        _world.Clock.Advance(FlowScheduler.Period);
        await check.ExecuteAsync(TestContext.Current.CancellationToken);
        await _world.RunsEndedAsync();

        // Assert
        Assert.True(interceptor.Ran);
        Assert.Single(_world.Source.Reads);
        Assert.Single(await _world.RunsAsync(flowId));
        Assert.True((await _world.FlowAsync(flowId)).NextDueAt > _world.Clock.GetUtcNow().UtcDateTime);
    }

    // A run that throws past the executor records no end and leaves the due time in the past. The flow is held back for
    // an interval rather than run again at every check, which would read from the provider every 5 seconds.
    [Fact]
    public async Task Schedule_RunThatThrowsPastTheExecutor_IsTriedAgainAfterAnIntervalNotAtEachCheck()
    {
        // Arrange
        const string Message = "Cannot record the Contoso board meeting";
        await _world.ActiveFlowAsync();
        _world.AtHook = (hook, _) => hook is RunHook.AfterBatchRead ? throw new InvalidOperationException(Message) : Task.CompletedTask;

        // Act
        await _world.TickAsync();
        await _world.RunsEndedAsync();
        for (var tick = 0; tick < 17; tick++)
        {
            await _world.TicksAsync(1);
            await _world.RunsEndedAsync();
        }

        var readsWithinTheShortestInterval = _world.Source.Reads.Count;
        for (var tick = 0; tick < 14; tick++)
        {
            await _world.TicksAsync(1);
            await _world.RunsEndedAsync();
        }

        // Assert: 85 seconds held back, and tried again by 155 seconds.
        Assert.Equal(1, readsWithinTheShortestInterval);
        Assert.Equal(2, _world.Source.Reads.Count);
        var entries = _world.Application.Logs.Entries;
        Assert.Contains(entries, entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Error && entry.Message.Contains(nameof(InvalidOperationException), StringComparison.Ordinal));
        Assert.DoesNotContain(entries, entry => entry.Message.Contains(Message, StringComparison.Ordinal) || entry.Exception is InvalidOperationException);
    }

    // "Run now" is the owner's own request: a flow held back after a run that threw runs at once.
    [Fact]
    public async Task RunNow_FlowHeldBackAfterARunThatThrew_StartsAtOnce()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        _world.AtHook = (hook, _) => hook is RunHook.AfterBatchRead && _world.Source.Reads.Count == 1 ? throw new InvalidOperationException() : Task.CompletedTask;
        await _world.TickAsync();
        await _world.RunsEndedAsync();

        // Act
        var started = _world.Slots.TryStart(flowId, RunReason.RunNow);
        await _world.RunsEndedAsync();

        // Assert
        Assert.IsType<RunSlotStart.Started>(started);
        Assert.Equal(2, _world.Source.Reads.Count);
    }

    private async Task<Guid> DueFlowAsync(string name, DateTime dueAt)
    {
        var flowId = await _world.ActiveFlowAsync(name);
        await _world.ChangeFlowAsync(flowId, flow => flow.RecordRun(dueAt.AddMinutes(-2), true, dueAt));
        return flowId;
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        do
        {
            current = Volatile.Read(ref target);
        }
        while (value > current && Interlocked.CompareExchange(ref target, value, current) != current);
    }

    // Runs the given work once, after the first query whose rows have been read.
    private sealed class AfterQuery(Func<Task> work) : DbCommandInterceptor
    {
        private Func<Task>? _work = work;

        public bool Ran { get; private set; }

        public override async ValueTask<InterceptionResult> DataReaderClosingAsync(DbCommand command, DataReaderClosingEventData eventData, InterceptionResult result)
        {
            if (Interlocked.Exchange(ref _work, null) is { } work)
            {
                await work();
                Ran = true;
            }

            return result;
        }
    }
}

// The scheduler's own service, built by hand on the world's clock: what it does with a check that fails and with a stop
// whose time runs out.
public sealed class FlowSchedulerServiceTests : IDisposable
{
    private readonly RunWorld _world = new();

    public void Dispose() => _world.Dispose();

    // An exception that escapes a hosted service's ExecuteAsync stops the whole host by default.
    [Fact]
    public async Task Tick_CheckThrowsAnUnexpectedException_LogsItsTypeAndChecksAgainAtTheNextTick()
    {
        // Arrange
        const string Message = "Cannot check the Contoso flows";
        var checks = 0;
        await using var failing = new ServiceCollection()
            .AddScoped<ScheduleDueFlows>(_ =>
            {
                Interlocked.Increment(ref checks);
                throw new InvalidOperationException(Message);
            })
            .BuildServiceProvider();
        using var scheduler = Scheduler(failing);
        await scheduler.StartAsync(TestContext.Current.CancellationToken);

        // Act
        _world.Clock.Advance(FlowScheduler.Period);
        await Eventually.WaitUntilAsync("the first check", () => Volatile.Read(ref checks) == 1);
        _world.Clock.Advance(FlowScheduler.Period);
        await Eventually.WaitUntilAsync("the second check", () => Volatile.Read(ref checks) == 2);
        var running = !scheduler.ExecuteTask!.IsCompleted;
        await scheduler.StopAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.True(running);
        var entries = _world.Application.Logs.Entries;
        Assert.Contains(entries, entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Warning && entry.Message.Contains(nameof(InvalidOperationException), StringComparison.Ordinal));
        Assert.DoesNotContain(entries, entry => entry.Message.Contains(Message, StringComparison.Ordinal) || entry.Exception is InvalidOperationException);
    }

    // The host gives its hosted services a shutdown timeout. A run that outlasts it does not make the stop fail: the
    // other services still stop, and the lease's still releases the lease.
    [Fact]
    public async Task Stop_ShutdownTimeoutEndsWhileARunIsUnderWay_EndsWithoutAnExceptionAndLogsIt()
    {
        // Arrange
        var flowId = await _world.ActiveFlowAsync();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _world.Source.DuringRead = _ => held.Task;
        using var scheduler = Scheduler(_world.Application.Services);
        await scheduler.StartAsync(TestContext.Current.CancellationToken);
        Assert.IsType<RunSlotStart.Started>(_world.Slots.TryStart(flowId, RunReason.Schedule));
        await Eventually.WaitUntilAsync("the run's read", () => _world.Source.Reads.Count == 1);
        using var timedOut = new CancellationTokenSource();
        await timedOut.CancelAsync();

        // Act
        var failure = await Record.ExceptionAsync(() => scheduler.StopAsync(timedOut.Token));
        held.SetResult();
        await _world.RunsEndedAsync();

        // Assert
        Assert.Null(failure);
        Assert.Contains(_world.Application.Logs.Entries, entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Warning && entry.Category == typeof(FlowScheduler).FullName);
    }

    private FlowScheduler Scheduler(IServiceProvider scopes) => new(
        scopes.GetRequiredService<IServiceScopeFactory>(),
        _world.Slots,
        _world.Clock,
        _world.Application.Services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<FlowScheduler>>());
}

// The scheduler's own service while the host stops: it waits for the runs it started (decided after the review of
// S-044).
public sealed class SchedulerShutdownTests : IDisposable
{
    private readonly RunWorld _world = new(keepPeriodic: typeof(FlowScheduler));

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task Stop_WhileARunIsWriting_WaitsForTheRunWhichSavesThatWriteUnderTheLeaseAndEndsInterrupted()
    {
        // Arrange
        await _world.ActiveFlowAsync();
        _world.Source.Batch(null, "cursor-1",
            SyntheticSource.Upsert("event-1", "Contoso planning", RunWorld.At(14, 10)),
            SyntheticSource.Upsert("event-2", "Fabrikam review", RunWorld.At(14, 12)),
            SyntheticSource.Upsert("event-3", "Northwind Traders call", RunWorld.At(15, 9)));
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _world.Target.Script = async (_, number) =>
        {
            if (number == 2)
            {
                writing.SetResult();
                await release.Task;
            }

            return null;
        };
        var leaseAtSaves = new List<bool>();
        _world.AtHook = (hook, services) =>
        {
            if (hook is RunHook.AfterLinkSaved)
            {
                lock (leaseAtSaves)
                {
                    leaseAtSaves.Add(services.GetRequiredService<InstanceLeaseHolder>().IsHeld);
                }
            }

            return Task.CompletedTask;
        };
        var lifetime = _world.Application.Services.GetRequiredService<IHostApplicationLifetime>();
        await _world.TickAsync();
        await writing.Task.WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);

        // Act
        var stop = _world.Application.DisposeAsync().AsTask();
        await Eventually.WaitUntilAsync("the application to stop", () => lifetime.ApplicationStopping.IsCancellationRequested);
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
        var stoppedBeforeTheWriteEnded = stop.IsCompleted;
        release.SetResult();
        await stop.WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);

        // Assert
        Assert.False(stoppedBeforeTheWriteEnded);
        Assert.Equal([true, true], leaseAtSaves);
        Assert.Equal(2, _world.Target.Requests.Count);
        var database = _world.Directory.DatabasePath;
        Assert.Equal(2L, SqliteFile.Scalar(database, "SELECT COUNT(*) FROM Links"));
        Assert.Equal(1L, SqliteFile.Scalar(database, "SELECT COUNT(*) FROM Runs WHERE Outcome IS NULL"));
        Assert.Equal(DBNull.Value, SqliteFile.Scalar(database, "SELECT CursorJson FROM Flows"));
    }
}

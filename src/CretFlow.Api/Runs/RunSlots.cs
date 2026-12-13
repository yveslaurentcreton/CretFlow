namespace CretFlow.Api.Runs;

// The runs this instance has under way: at most one per flow and at most four overall (REQ-043). Each run executes in a
// dependency-injection scope of its own with the application's stopping token, never a request's, and in the
// background: the caller learns only whether it started. Nothing escapes a run; what still would is logged by its type
// only, since an exception's message may hold calendar content, and holds the flow back from the schedule for an
// interval with jitter, since such a run records no next due time. The scheduler waits here for the runs when the host
// stops.
internal sealed partial class RunSlots(
    IServiceScopeFactory scopes,
    RunProgress progress,
    IHostApplicationLifetime lifetime,
    TimeProvider timeProvider,
    ILogger<RunSlots> logger)
{
    public const int Capacity = 4;

    private readonly IServiceScopeFactory _scopes = scopes;
    private readonly RunProgress _progress = progress;
    private readonly IHostApplicationLifetime _lifetime = lifetime;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<RunSlots> _logger = logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Task> _running = [];

    // Per flow, the number of the last run end (from _ends), so a check that read the due times before that end does not
    // start the flow again on a due time the run has since moved.
    private readonly Dictionary<Guid, long> _endedAt = [];

    // Per flow whose last run threw past the executor, the time before which the schedule does not start it again.
    private readonly Dictionary<Guid, DateTime> _heldBackUntil = [];
    private long _ends;

    public int Running
    {
        get
        {
            lock (_gate)
            {
                return _running.Count;
            }
        }
    }

    // A mark taken before a check reads the due flows: TryStart refuses a flow whose run ended after it.
    public long Mark()
    {
        lock (_gate)
        {
            return _ends;
        }
    }

    // Starts a run of the flow in a free slot. A flow with a run under way, here or anywhere in this process
    // (RunProgress), gets no second one; nor does a flow whose run ended after the given mark, or, for the schedule, a
    // flow held back after a run that threw. Without a free slot, or once the application is stopping, nothing starts.
    public RunSlotStart TryStart(Guid flowId, RunReason reason, long? dueAsOfMark = null) =>
        TryStart(flowId, reason is RunReason.Schedule, dueAsOfMark, scope => ExecuteAsync(scope, flowId, reason));

    // Starts the removal of the mirrors of a flow in Deleting (DeletionRun, S-050) under the same rules, from the
    // schedule. It takes one of the slots, since it writes to the target like a run and the host waits for it when it
    // stops, so a removal Google accepted is saved under the lease.
    public RunSlotStart TryStartDeletion(Guid flowId, long? dueAsOfMark = null) =>
        TryStart(flowId, scheduled: true, dueAsOfMark, scope => scope.GetRequiredService<DeletionRun>().ExecuteAsync(flowId, _lifetime.ApplicationStopping));

    private RunSlotStart TryStart(Guid flowId, bool scheduled, long? dueAsOfMark, Func<IServiceProvider, Task> work)
    {
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            if (_running.ContainsKey(flowId)
                || _progress.IsActive(flowId)
                || (dueAsOfMark is { } mark && _endedAt.TryGetValue(flowId, out var ended) && ended > mark)
                || (scheduled && _heldBackUntil.TryGetValue(flowId, out var until) && now < until))
            {
                return new RunSlotStart.FlowBusy();
            }

            if (_lifetime.ApplicationStopping.IsCancellationRequested)
            {
                return new RunSlotStart.Stopping();
            }

            if (_running.Count >= Capacity)
            {
                return new RunSlotStart.NoFreeSlot();
            }

            _heldBackUntil.Remove(flowId);

            // The run removes itself under the same lock, so it cannot end before it is added.
            _running[flowId] = Task.Run(() => RunAsync(flowId, work));
            return new RunSlotStart.Started(now);
        }
    }

    // Returns once no run is under way any more.
    public async Task WaitForRunsAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task[] running;
            lock (_gate)
            {
                running = [.. _running.Values];
            }

            if (running.Length == 0)
            {
                return;
            }

            await Task.WhenAll(running).WaitAsync(cancellationToken);
        }
    }

    private async Task ExecuteAsync(IServiceProvider scope, Guid flowId, RunReason reason)
    {
        var execution = await scope.GetRequiredService<ExecuteRun>().ExecuteAsync(flowId, reason, _lifetime.ApplicationStopping);
        if (execution is RunExecution.NotStarted notStarted)
        {
            LogNotStarted(_logger, flowId, notStarted.Reason);
        }
    }

    private async Task RunAsync(Guid flowId, Func<IServiceProvider, Task> work)
    {
        var threw = false;
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            await work(scope.ServiceProvider);
        }
        catch (Exception exception)
        {
            threw = true;
            LogRunThrew(_logger, flowId, exception.GetType().FullName);
        }
        finally
        {
            lock (_gate)
            {
                _running.Remove(flowId);
                _endedAt[flowId] = ++_ends;
                if (threw)
                {
                    _heldBackUntil[flowId] = DueTimes.Next(_timeProvider.GetUtcNow().UtcDateTime, DueTimes.DefaultInterval, Random.Shared);
                }
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "No run of flow {FlowId} started: {Reason}")]
    private static partial void LogNotStarted(ILogger logger, Guid flowId, RunNotStartedReason reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "The run of flow {FlowId} ended with {ExceptionType}; the schedule starts the flow again after an interval")]
    private static partial void LogRunThrew(ILogger logger, Guid flowId, string? exceptionType);
}

// What TryStart did: started the run at the given time, or not, because the flow has a run under way or is not due here
// after all, every slot is taken, or the application is stopping.
internal abstract record RunSlotStart
{
    private RunSlotStart()
    {
    }

    public sealed record Started(DateTime StartedAt) : RunSlotStart;

    public sealed record FlowBusy : RunSlotStart;

    public sealed record NoFreeSlot : RunSlotStart;

    public sealed record Stopping : RunSlotStart;
}

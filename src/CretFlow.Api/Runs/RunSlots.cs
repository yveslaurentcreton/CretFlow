namespace CretFlow.Api.Runs;

// The runs this instance has under way: at most one per flow and at most four overall (REQ-043). Each run executes in a
// dependency-injection scope of its own with the application's stopping token, never a request's, and in the
// background: the caller learns only whether it started. Nothing escapes a run; what still would is logged by its type
// only, since an exception's message may hold calendar content. The scheduler waits here for the runs when the host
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

    // Starts a run of the flow in a free slot. A flow with a run under way, here or anywhere in this process
    // (RunProgress), gets no second one; without a free slot, or once the application is stopping, nothing starts.
    public RunSlotStart TryStart(Guid flowId, RunReason reason)
    {
        lock (_gate)
        {
            if (_running.ContainsKey(flowId) || _progress.IsActive(flowId))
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

            var startedAt = _timeProvider.GetUtcNow().UtcDateTime;

            // The run removes itself under the same lock, so it cannot end before it is added.
            _running[flowId] = Task.Run(() => RunAsync(flowId, reason));
            return new RunSlotStart.Started(startedAt);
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

    private async Task RunAsync(Guid flowId, RunReason reason)
    {
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var execution = await scope.ServiceProvider.GetRequiredService<ExecuteRun>().ExecuteAsync(flowId, reason, _lifetime.ApplicationStopping);
            if (execution is RunExecution.NotStarted notStarted)
            {
                LogNotStarted(_logger, flowId, notStarted.Reason);
            }
        }
        catch (Exception exception)
        {
            LogRunThrew(_logger, flowId, exception.GetType().FullName);
        }
        finally
        {
            lock (_gate)
            {
                _running.Remove(flowId);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "No run of flow {FlowId} started: {Reason}")]
    private static partial void LogNotStarted(ILogger logger, Guid flowId, RunNotStartedReason reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "The run of flow {FlowId} ended with {ExceptionType}; the next due time stays as it was")]
    private static partial void LogRunThrew(ILogger logger, Guid flowId, string? exceptionType);
}

// What TryStart did: started the run at the given time, or not, because the flow has a run under way, every slot is
// taken, or the application is stopping.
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

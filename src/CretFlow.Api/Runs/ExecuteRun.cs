using CretFlow.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Runs;

// One run of one flow, end to end, through the steps of RunSteps in order. It works only under the instance lease
// (REQ-044) and only one run of a flow at a time. It is not called from HTTP: the scheduler (S-021) calls it in a scope
// of its own. A stop from a node ends the run without an exception; a run that lost the lease or whose application is
// stopping ends before its next write, as far as it got.
internal sealed partial class ExecuteRun(
    IServiceProvider services,
    InstanceLeaseHolder lease,
    RunProgress progress,
    IHostApplicationLifetime lifetime,
    TimeProvider timeProvider,
    ILogger<ExecuteRun> logger)
{
    private readonly IServiceProvider _services = services;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly RunProgress _progress = progress;
    private readonly IHostApplicationLifetime _lifetime = lifetime;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<ExecuteRun> _logger = logger;

    public async Task<RunExecution> ExecuteAsync(Guid flowId, RunReason reason, CancellationToken cancellationToken)
    {
        if (!_lease.IsHeld)
        {
            return new RunExecution.NotStarted(RunNotStartedReason.NoLease);
        }

        // The run's id is chosen before it claims its flow, so the activity history knows which run is in progress.
        var runId = Guid.NewGuid();
        if (!_progress.TryStart(flowId, runId))
        {
            return new RunExecution.NotStarted(RunNotStartedReason.AlreadyRunning);
        }

        try
        {
            using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.ApplicationStopping);
            var run = new RunState(flowId, runId, reason, _timeProvider.GetTimestamp(), _timeProvider.GetUtcNow().UtcDateTime, stopping.Token);
            foreach (var stepType in RunSteps.InOrder)
            {
                var step = (IRunStep)_services.GetRequiredService(stepType);
                if (run.IsAbandoned)
                {
                    break;
                }

                if (run.HasEnded && !step.RunsAfterEnd)
                {
                    continue;
                }

                try
                {
                    await step.RunAsync(run, cancellationToken);
                }
                catch (Exception exception) when (exception is DbUpdateException or ConcurrentUpdateException && run.Run is not null)
                {
                    // A flow deleted during its run (S-050) takes its links and retry items with it, so the run's next
                    // save of one fails. The run ends as interrupted, as far as it got; any other failure is not ours.
                    if (await FlowExistsAsync(flowId))
                    {
                        throw;
                    }

                    LogFlowGone(_logger, flowId, run.Run.Id);
                    run.Interrupt();
                    break;
                }
            }

            if (run.Result is RunExecution.Interrupted interrupted)
            {
                LogInterrupted(_logger, flowId, interrupted.RunId);
            }

            return run.Result ?? throw new InvalidOperationException("The run's steps ended without a result.");
        }
        finally
        {
            _progress.Finish(flowId);
        }
    }

    private async Task<bool> FlowExistsAsync(Guid flowId)
    {
        _services.GetRequiredService<IUnitOfWork>().DiscardChanges();
        return await _services.GetRequiredService<CretFlowDbContext>().Flows.AsNoTracking().AnyAsync(flow => flow.Id == flowId, CancellationToken.None);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Run {RunId} of flow {FlowId} ended because the flow was deleted during the run")]
    private static partial void LogFlowGone(ILogger logger, Guid flowId, Guid runId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Run {RunId} of flow {FlowId} ended before its end: the instance lease was lost, the application is stopping, or the flow was saved during each attempt to record the end; the cursor stays")]
    private static partial void LogInterrupted(ILogger logger, Guid flowId, Guid runId);
}

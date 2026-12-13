using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Runs;

// Reads the batch from the stored cursor. A re-baseline is read when the run was asked for one, when the flow has no
// cursor yet, or when its re-baseline is due, a restart after it included (REQ-025). A stored cursor that the provider
// rejects is the trigger's to answer in the same read, with a snapshot noted deltaRejected; until that snapshot is
// applied the rejected cursor stays stored and is rejected again. A snapshot is recorded as a re-baseline, with
// deltaRejected as the note when the stored delta state was rejected. A read that throws fails the run with the code
// read.{exception type}, the cursor unchanged; the exception's message is stored and logged nowhere, since it may hold
// calendar content.
internal sealed partial class ReadStep(IRunHooks hooks, RunProgress progress, TimeProvider timeProvider, ILogger<ReadStep> logger) : IRunStep
{
    public const string Step = "read";

    private readonly IRunHooks _hooks = hooks;
    private readonly RunProgress _progress = progress;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<ReadStep> _logger = logger;

    public async Task RunAsync(RunState run, CancellationToken cancellationToken)
    {
        var chain = run.Chain!;
        var mode = run.RequestedReason is RunReason.Rebaseline || run.CursorJson is null || run.NextRebaselineAt <= _timeProvider.GetUtcNow().UtcDateTime
            ? ReadMode.Rebaseline
            : ReadMode.Ordinary;
        var tally = run.Tally(chain.Trigger.Id);
        tally.Reached = true;
        var started = _timeProvider.GetTimestamp();
        TriggerResult result;
        try
        {
            result = await chain.TriggerNode.ReadAsync(new TriggerRequest(chain.Trigger.ConnectionId, chain.Trigger.Settings, run.CursorJson, mode), run.Context, run.Stopping);
        }
        catch (OperationCanceledException) when (run.Stopping.IsCancellationRequested)
        {
            run.Interrupt();
            return;
        }
        catch (Exception exception)
        {
            LogReadThrew(_logger, run.FlowId, chain.Trigger.Id, exception.GetType().Name);
            run.Fail(RunValues.Thrown(Step, exception));
            return;
        }
        finally
        {
            tally.Duration += _timeProvider.GetElapsedTime(started);
        }

        switch (result)
        {
            case TriggerResult.Read read:
                run.Batch = read.Batch;
                tally.Counts.Read = read.Batch.Items.Count;
                run.Total.Read = read.Batch.Items.Count;
                _progress.BatchRead(run.FlowId, read.Batch.Items.Count);
                if (read.Batch.IsSnapshot)
                {
                    run.Run.Describe(RunReason.Rebaseline, read.Batch.SnapshotReason is SnapshotReason.DeltaRejected ? RunNotes.DeltaRejected : null);
                }

                await _hooks.AtAsync(RunHook.AfterBatchRead, run.FlowId, cancellationToken);
                break;
            case TriggerResult.Stop stop:
                run.Stop(stop.Reason, chain.Trigger.Id);
                break;
            case TriggerResult.Failed failed:
                run.Fail(RunValues.Code(failed.ErrorCode));
                break;
            default:
                throw new InvalidOperationException($"The trigger answered {result.GetType().Name}, which the run does not know.");
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The trigger {NodeId} of flow {FlowId} threw {ExceptionType} while reading its batch; the run failed and the cursor stays")]
    private static partial void LogReadThrew(ILogger logger, Guid flowId, string nodeId, string exceptionType);
}

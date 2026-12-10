using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Runs;

// Reads the batch from the stored cursor. A re-baseline is read when the run was asked for one, when the flow has no
// cursor yet, or when its re-baseline is due; S-021 decides the rest of the read mode. A snapshot is recorded as a
// re-baseline, with deltaRejected as the note when the stored delta state was rejected.
internal sealed class ReadStep(IRunHooks hooks, RunProgress progress, TimeProvider timeProvider) : IRunStep
{
    private readonly IRunHooks _hooks = hooks;
    private readonly RunProgress _progress = progress;
    private readonly TimeProvider _timeProvider = timeProvider;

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
}

using CretFlow.Api.Data;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Runs;

// Reads the flow's due retry items again (REQ-042): those not abandoned whose next attempt has passed, the longest due
// first, at most 50 a run. Each is read through the trigger's ReadOneAsync against the current source, and its answer
// joins the batch: found is an upsert, deleted or cancelled a removal, unreadable a failed attempt, so the items go
// through shape, guard and apply like the batch's own. A key the batch holds is not read: the batch is newer. A read
// that throws for one item is that item's failed attempt, coded with the step and the exception's type only; the run
// goes on. A run that only did retries is recorded with the reason retry.
internal sealed partial class RetryStep(
    IRetryItemRepository retryItems,
    IUnitOfWork unitOfWork,
    RunProgress progress,
    TimeProvider timeProvider,
    ILogger<RetryStep> logger) : IRunStep
{
    public const string Step = "retry";

    public const int MaximumPerRun = 50;

    private readonly IRetryItemRepository _retryItems = retryItems;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly RunProgress _progress = progress;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<RetryStep> _logger = logger;

    public async Task RunAsync(RunState run, CancellationToken cancellationToken)
    {
        var chain = run.Chain!;
        var batch = run.Batch!;
        var due = await _retryItems.ListDueAsync(run.FlowId, _timeProvider.GetUtcNow().UtcDateTime, MaximumPerRun, cancellationToken);

        // The apply reads every retry item again when it changes it.
        _unitOfWork.DiscardChanges();
        var inBatch = batch.Items.Select(item => item.SourceKey).ToHashSet(StringComparer.Ordinal);
        var tally = run.Tally(chain.Trigger.Id);
        var retried = new List<SourceItem>();
        foreach (var retry in due.Where(retry => !inBatch.Contains(retry.SourceKey)))
        {
            if (run.Stopping.IsCancellationRequested)
            {
                run.Interrupt();
                return;
            }

            var started = _timeProvider.GetTimestamp();
            SourceItem item;
            try
            {
                item = await chain.TriggerNode.ReadOneAsync(chain.Trigger.ConnectionId, retry.SourceKey, run.Context, run.Stopping);
            }
            catch (OperationCanceledException) when (run.Stopping.IsCancellationRequested)
            {
                run.Interrupt();
                return;
            }
            catch (Exception exception)
            {
                LogReadOneThrew(_logger, run.FlowId, chain.Trigger.Id, exception.GetType().Name);
                item = new SourceUnreadable(retry.SourceKey, RunValues.Thrown(Step, exception));
            }
            finally
            {
                tally.Duration += _timeProvider.GetElapsedTime(started);
            }

            retried.Add(item.SourceKey == retry.SourceKey ? item : new SourceUnreadable(retry.SourceKey, $"{Step}.otherSourceKey"));
        }

        if (retried.Count == 0)
        {
            return;
        }

        if (batch.Items.Count == 0 && !batch.IsSnapshot && run.RequestedReason is RunReason.Schedule)
        {
            run.Run.Describe(RunReason.Retry, run.Run.Note);
        }

        run.Batch = batch with { Items = [.. batch.Items, .. retried] };
        tally.Counts.Read += retried.Count;
        run.Total.Read += retried.Count;
        _progress.BatchRead(run.FlowId, run.Batch.Items.Count);
    }

    // The type only: an exception's message may hold the item's content.
    [LoggerMessage(Level = LogLevel.Warning, Message = "The trigger {NodeId} of flow {FlowId} threw {ExceptionType} while reading a retry item; the item counts a failed attempt")]
    private static partial void LogReadOneThrew(ILogger logger, Guid flowId, string nodeId, string exceptionType);
}

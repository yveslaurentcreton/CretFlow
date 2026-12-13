using CretFlow.Api.Data;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Runs;

// The reconcile after the guard passed (REQ-027): each retirement is saved with its run item, one transaction each, and
// each candidate is read once more by its source key. Removed or cancelled gives a removal, found gives an upsert (the
// event moved, or changed while the delta missed it), which the processors shape as any other, and a failed read an
// unreadable item for the retry set. An exception the trigger throws for one candidate is that item's failure, coded
// reconcile.{exception type} and never with its message; the run goes on. What the reads give joins the batch after its
// other items, so the apply removes or updates them after the snapshot's own items.
internal sealed partial class ReconcileConfirmation(
    ILinkRepository links,
    IRunRepository runs,
    IUnitOfWork unitOfWork,
    InstanceLeaseHolder lease,
    ShapeStep shape,
    RunProgress progress,
    TimeProvider timeProvider,
    ILogger<ReconcileConfirmation> logger)
{
    private readonly ILinkRepository _links = links;
    private readonly IRunRepository _runs = runs;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly ShapeStep _shape = shape;
    private readonly RunProgress _progress = progress;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<ReconcileConfirmation> _logger = logger;

    public async Task RunAsync(RunState run, CancellationToken cancellationToken)
    {
        var chain = run.Chain!;
        foreach (var retirement in run.Guard.Retirements)
        {
            if (run.Stopping.IsCancellationRequested || !_lease.IsHeld)
            {
                run.Interrupt();
                return;
            }

            await RetireAsync(run, retirement);
        }

        var tally = run.Tally(chain.Trigger.Id);
        foreach (var candidate in run.Guard.Candidates)
        {
            if (run.Stopping.IsCancellationRequested || !_lease.IsHeld)
            {
                run.Interrupt();
                return;
            }

            tally.Counts.Read++;
            run.Total.Read++;
            var started = _timeProvider.GetTimestamp();
            SourceItem item;
            try
            {
                item = await chain.TriggerNode.ReadOneAsync(chain.Trigger.ConnectionId, candidate.SourceKey, run.Context, run.Stopping);
            }
            catch (OperationCanceledException) when (run.Stopping.IsCancellationRequested)
            {
                run.Interrupt();
                return;
            }
            catch (Exception exception)
            {
                LogReadThrew(_logger, run.FlowId, chain.Trigger.Id, exception.GetType().Name);
                item = new SourceUnreadable(candidate.SourceKey, RunValues.Thrown(ReconcileStep.Step, exception));
            }
            finally
            {
                tally.Duration += _timeProvider.GetElapsedTime(started);
            }

            var planned = item is SourceUpsert ? _shape.Shape(run, chain, item) : new PlannedItem(item, null, null);
            if (planned is null)
            {
                run.Interrupt();
                return;
            }

            run.Items.Add(planned);
        }

        _progress.SetTotal(run.FlowId, run.Items.Count);
    }

    // The event ended before the new window: the mirror stays on the target as history, and the link is no longer
    // followed.
    private async Task RetireAsync(RunState run, ActiveLink retirement)
    {
        if (await _links.FindAsync(run.FlowId, retirement.SourceKey, CancellationToken.None) is not { State: LinkState.Active } link)
        {
            _unitOfWork.DiscardChanges();
            return;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        link.Retire();
        var nodeId = run.Chain!.Trigger.Id;
        _runs.AddItem(new RunItem(Guid.NewGuid(), run.Run.Id, run.NextItemPosition++, now, RunItemAction.Retired, link.Id, nodeId, RunValues.SourceKeyHash(link.SourceKey))
        {
            EventStartUtc = link.StartUtc,
        });
        run.Tally(nodeId).Counts.Retired++;
        run.Total.Retired++;
        if (!run.RunSaved)
        {
            _runs.Add(run.Run);
        }

        // Not cancelled, as every per-item save.
        await _unitOfWork.SaveChangesAsync(CancellationToken.None);
        run.RunSaved = true;
        _unitOfWork.DiscardChanges();
    }

    // The type only: an exception's message may hold the item's content.
    [LoggerMessage(Level = LogLevel.Warning, Message = "The trigger {NodeId} of flow {FlowId} threw {ExceptionType} while confirming a link the re-baseline lacks; the item goes to the retry set")]
    private static partial void LogReadThrew(ILogger logger, Guid flowId, string nodeId, string exceptionType);
}

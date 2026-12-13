using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Runs;

// Collapses the items of one source key to the last one (REQ-038), then shapes each upsert through the processors in
// order: the first that filters it out ends it, otherwise the action gets the last processor's mirror. Removals and
// unreadable items pass no processor: there is nothing to map. A processor that throws for an item fails that item
// only (ApplyStep records it); the run's own cancellation interrupts the run.
internal sealed partial class ShapeStep(RunProgress progress, TimeProvider timeProvider, ILogger<ShapeStep> logger) : IRunStep
{
    public const string Step = "shape";

    private readonly RunProgress _progress = progress;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<ShapeStep> _logger = logger;

    public Task RunAsync(RunState run, CancellationToken cancellationToken)
    {
        var chain = run.Chain!;
        var items = run.Batch!.Items;
        var lastIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < items.Count; index++)
        {
            lastIndex[items[index].SourceKey] = index;
        }

        foreach (var processor in chain.Processors)
        {
            run.Tally(processor.Id).Reached = true;
        }

        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (lastIndex[item.SourceKey] != index)
            {
                continue;
            }

            if (item is not SourceUpsert)
            {
                run.Items.Add(new PlannedItem(item, null, null));
                continue;
            }

            if (Shape(run, chain, item) is not { } planned)
            {
                // The run is cancelled: it ends here, before any item is applied.
                run.Interrupt();
                return Task.CompletedTask;
            }

            run.Items.Add(planned);
        }

        _progress.SetTotal(run.FlowId, run.Items.Count);
        return Task.CompletedTask;
    }

    // Null when the run's cancellation reached the processor. Anything else a processor throws is this item's failure,
    // not the run's: one item a processor cannot map must not stop the flow.
    internal PlannedItem? Shape(RunState run, FlowChain chain, SourceItem item)
    {
        ShapeResult? result = null;
        foreach (var processor in chain.Processors)
        {
            var tally = run.Tally(processor.Id);
            tally.Counts.Read++;
            var started = _timeProvider.GetTimestamp();
            try
            {
                result = ((IProcessorNode)processor.Type).Shape(item, processor.Settings);
            }
            catch (OperationCanceledException) when (run.Stopping.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception exception)
            {
                LogItemThrew(_logger, run.FlowId, processor.Id, exception.GetType().Name);
                return new PlannedItem(item, null, null, processor.Id, RunValues.Thrown(Step, exception));
            }
            finally
            {
                tally.Duration += _timeProvider.GetElapsedTime(started);
            }

            if (result is FilteredOut)
            {
                return new PlannedItem(item, result, processor.Id);
            }
        }

        return new PlannedItem(item, result, null);
    }

    // The type only: an exception's message may hold the item's content.
    [LoggerMessage(Level = LogLevel.Warning, Message = "Processor {NodeId} of flow {FlowId} threw {ExceptionType} for an item; the item goes to the retry set")]
    private static partial void LogItemThrew(ILogger logger, Guid flowId, string nodeId, string exceptionType);
}

using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Runs;

// Collapses the items of one source key to the last one (REQ-038), then shapes each upsert through the processors in
// order: the first that filters it out ends it, otherwise the action gets the last processor's mirror. Removals and
// unreadable items pass no processor: there is nothing to map.
internal sealed class ShapeStep(RunProgress progress, TimeProvider timeProvider) : IRunStep
{
    private readonly RunProgress _progress = progress;
    private readonly TimeProvider _timeProvider = timeProvider;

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

            run.Items.Add(item is SourceUpsert ? Shape(run, chain, item) : new PlannedItem(item, null, null));
        }

        _progress.SetTotal(run.FlowId, run.Items.Count);
        return Task.CompletedTask;
    }

    private PlannedItem Shape(RunState run, FlowChain chain, SourceItem item)
    {
        ShapeResult? result = null;
        foreach (var processor in chain.Processors)
        {
            var tally = run.Tally(processor.Id);
            tally.Counts.Read++;
            var started = _timeProvider.GetTimestamp();
            result = ((IProcessorNode)processor.Type).Shape(item, processor.Settings);
            tally.Duration += _timeProvider.GetElapsedTime(started);
            if (result is FilteredOut)
            {
                return new PlannedItem(item, result, processor.Id);
            }
        }

        return new PlannedItem(item, result, null);
    }
}

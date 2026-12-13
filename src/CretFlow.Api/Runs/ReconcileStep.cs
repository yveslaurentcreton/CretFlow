namespace CretFlow.Api.Runs;

// The source-side reconcile of a re-baseline (REQ-027), for a snapshot batch only: the flow's active links that the
// snapshot did not return, split by the new window. A link that ended before the window's start is retired, without a
// request; one inside the window is a candidate removal, which the guard counts before any read and which is confirmed
// with a read once the guard passed; one that starts at or after the window's end is left alone. A link whose key is
// now a series master is not returned by the snapshot either, and its confirmation answers the removal. Nothing is
// written here: the retirements wait for the guard too.
internal sealed class ReconcileStep(ILinkRepository links) : IRunStep
{
    public const string Step = "reconcile";

    private readonly ILinkRepository _links = links;

    public async Task RunAsync(RunState run, CancellationToken cancellationToken)
    {
        var batch = run.Batch!;
        if (!batch.IsSnapshot)
        {
            return;
        }

        var returned = batch.Items.Select(item => item.SourceKey).ToHashSet(StringComparer.Ordinal);
        foreach (var link in await _links.ListActiveAsync(run.FlowId, null, CancellationToken.None))
        {
            if (returned.Contains(link.SourceKey))
            {
                continue;
            }

            if (link.EndUtc <= batch.Window.StartUtc)
            {
                run.Guard.Retirements.Add(link);
            }
            else if (link.StartUtc < batch.Window.EndUtc)
            {
                run.Guard.Candidates.Add(link);
            }
        }
    }
}

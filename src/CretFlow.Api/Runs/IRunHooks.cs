namespace CretFlow.Api.Runs;

// Named points of a run, where tests stop the process to prove what a crash there leaves behind (the crash points of
// the architecture's delivery semantics). In production nothing listens.
internal interface IRunHooks
{
    Task AtAsync(RunHook hook, Guid flowId, CancellationToken cancellationToken);
}

internal enum RunHook
{
    // The trigger returned its batch; nothing is written yet.
    AfterBatchRead,

    // The action wrote to the target; its link is not saved yet.
    AfterTargetWrite,

    // An item's link (or retry item) and its run item are saved.
    AfterLinkSaved,

    // The cursor, the run summary and the next due time are saved.
    AfterCursorSaved,

    // Before each item of a snapshot batch (a re-baseline) is applied.
    DuringRebaselineApply,

    // The stop marker's id is saved on the flow; nothing is sent to Google for it yet (S-039).
    MarkerIntended,

    // Google wrote or removed the stop marker; the flow does not know it yet (S-039).
    AfterMarkerWrite,
}

internal sealed class NoRunHooks : IRunHooks
{
    public Task AtAsync(RunHook hook, Guid flowId, CancellationToken cancellationToken) => Task.CompletedTask;
}

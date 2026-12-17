using System.Collections.Concurrent;

namespace CretFlow.Api.Runs;

// Per flow, whether a run is active and how far it got (REQ-046): the items read, and the items done (applied, skipped
// or put in the retry set) of the total the run will apply. In memory only: after a restart no run is active. The flows
// list (S-027) and the flows screen read it.
internal sealed class RunProgress
{
    private readonly ConcurrentDictionary<Guid, Counter> _active = new();

    // False when a run of the flow is active already: one run per flow at a time. A run gives its id, which the activity
    // history uses to tell the run in progress from an older interrupted one; a change that must not meet a run, such as
    // a delete or a save of other connections, claims the flow without one.
    public bool TryStart(Guid flowId, Guid? runId = null) => _active.TryAdd(flowId, new Counter(runId));

    // The removal of a deleted flow's mirrors (S-050) claims the flow without a run, but writes to the target for as long
    // as the mirrors take: a change that waits for a short hold refuses it at once, as a run (S-056).
    public bool TryStartRemoval(Guid flowId) => _active.TryAdd(flowId, new Counter(runId: null, removal: true));

    // The check of stopped flows (S-039) holds the flow while it writes the stop marker, and an answer to held removals
    // (S-055) while it reads, compares and saves, so that neither a run nor a delete meets them; neither is a run, so
    // neither shows progress.
    public bool TryHold(Guid flowId) => _active.TryAdd(flowId, new Counter(runId: null, shown: false));

    public void Finish(Guid flowId)
    {
        if (_active.TryRemove(flowId, out var counter))
        {
            counter.Released.TrySetResult();
        }
    }

    public bool IsActive(Guid flowId) => _active.ContainsKey(flowId);

    // What holds the flow now, if anything: a run (with its id), the removal of its mirrors, or a claim or hold of
    // neither, and a task that ends when it is released, for a change that waits for a short hold rather than refusing
    // (S-055, S-056).
    public RunProgressHolder? Holder(Guid flowId) =>
        _active.TryGetValue(flowId, out var counter) ? new RunProgressHolder(counter.RunId, counter.Removal, counter.Released.Task) : null;

    // The id of the run in progress for the flow; null when none is, or when the flow is claimed without a run.
    public Guid? ActiveRunId(Guid flowId) => _active.TryGetValue(flowId, out var counter) ? counter.RunId : null;

    public RunProgressSnapshot? Find(Guid flowId) =>
        _active.TryGetValue(flowId, out var counter) && counter.Shown
            ? new RunProgressSnapshot(Volatile.Read(ref counter.Read), Volatile.Read(ref counter.Applied), Volatile.Read(ref counter.Total))
            : null;

    public void AddRead(Guid flowId, int count)
    {
        if (_active.TryGetValue(flowId, out var counter))
        {
            Interlocked.Add(ref counter.Read, count);
        }
    }

    // The batch is read: at least its items count as read, whatever the trigger reported page by page.
    public void BatchRead(Guid flowId, int count)
    {
        if (_active.TryGetValue(flowId, out var counter))
        {
            int read;
            do
            {
                read = Volatile.Read(ref counter.Read);
            }
            while (read < count && Interlocked.CompareExchange(ref counter.Read, count, read) != read);
        }
    }

    public void SetTotal(Guid flowId, int total)
    {
        if (_active.TryGetValue(flowId, out var counter))
        {
            Volatile.Write(ref counter.Total, total);
        }
    }

    public void AddApplied(Guid flowId)
    {
        if (_active.TryGetValue(flowId, out var counter))
        {
            Interlocked.Increment(ref counter.Applied);
        }
    }

    private sealed class Counter(Guid? runId, bool shown = true, bool removal = false)
    {
        public readonly Guid? RunId = runId;
        public readonly bool Shown = shown;
        public readonly bool Removal = removal;
        public readonly TaskCompletionSource Released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Read;
        public int Applied;
        public int Total;
    }
}

// Read: items the trigger read so far. Applied of Total: items done of the items the run applies, once they are known.
internal sealed record RunProgressSnapshot(int Read, int Applied, int Total);

// What holds a flow in RunProgress: RunId for a run, null for a claim or hold that is not one; Removal for the removal of
// a deleted flow's mirrors; Released ends when it is released.
internal sealed record RunProgressHolder(Guid? RunId, bool Removal, Task Released)
{
    // A run or the removal of the mirrors: work that writes to the target for a while, which a change does not wait for.
    public bool Writes => RunId is not null || Removal;
}

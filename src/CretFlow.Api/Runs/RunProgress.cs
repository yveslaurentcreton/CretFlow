using System.Collections.Concurrent;

namespace CretFlow.Api.Runs;

// Per flow, whether a run is active and how far it got (REQ-046): the items read, and the items done (applied, skipped
// or put in the retry set) of the total the run will apply. In memory only: after a restart no run is active. The flows
// list (S-027) and the flows screen read it.
internal sealed class RunProgress
{
    private readonly ConcurrentDictionary<Guid, Counter> _active = new();

    // False when a run of the flow is active already: one run per flow at a time. A run gives its id, which the activity
    // history uses to tell the run in progress from an older interrupted one; the removal of a deleted flow's mirrors
    // claims the flow without a run.
    public bool TryStart(Guid flowId, Guid? runId = null) => _active.TryAdd(flowId, new Counter(runId));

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

    // What holds the flow now, if anything: a run (with its id) or a claim or hold without one, and a task that ends
    // when it is released, for a change that waits for a short hold rather than refusing (S-055).
    public RunProgressHolder? Holder(Guid flowId) =>
        _active.TryGetValue(flowId, out var counter) ? new RunProgressHolder(counter.RunId, counter.Released.Task) : null;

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

    private sealed class Counter(Guid? runId, bool shown = true)
    {
        public readonly Guid? RunId = runId;
        public readonly bool Shown = shown;
        public readonly TaskCompletionSource Released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Read;
        public int Applied;
        public int Total;
    }
}

// Read: items the trigger read so far. Applied of Total: items done of the items the run applies, once they are known.
internal sealed record RunProgressSnapshot(int Read, int Applied, int Total);

// What holds a flow in RunProgress: RunId for a run, null for a claim or hold that is not one; Released ends when it is
// released.
internal sealed record RunProgressHolder(Guid? RunId, Task Released);

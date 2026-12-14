namespace CretFlow.Api.Runs;

// The record of one run of one flow (REQ-049). It keeps the flow's id without a foreign key and the flow's name at the
// time of the run, so a run outlives its flow until its retention (S-028). The note is a code such as deltaRejected
// or removalsHeld, never content. A run is stored with its first applied item, or at its end when it applied none; a
// run whose process stopped before its end keeps no outcome and no duration.
internal sealed class Run
{
    public const int NoteMaximumLength = 64;

    private Run()
    {
    }

    public Guid Id { get; private set; }

    public Guid FlowId { get; private set; }

    public string FlowName { get; private set; } = "";

    public long FlowVersion { get; private set; }

    public RunReason Reason { get; private set; }

    public string? Note { get; private set; }

    public DateTime StartedAt { get; private set; }

    public TimeSpan? Duration { get; private set; }

    public RunOutcome? Outcome { get; private set; }

    public RunCounts Counts { get; private set; } = new();

    public static Run Start(Guid id, Guid flowId, string flowName, long flowVersion, RunReason reason, DateTime startedAt) => new()
    {
        Id = id,
        FlowId = flowId,
        FlowName = flowName,
        FlowVersion = flowVersion,
        Reason = reason,
        StartedAt = startedAt,
    };

    // What the run turned out to be once its batch was read: a snapshot is recorded as a re-baseline, with its cause.
    public void Describe(RunReason reason, string? note)
    {
        Reason = reason;
        Note = note;
    }

    public void Finish(RunReason reason, string? note, RunOutcome outcome, TimeSpan duration, RunCounts counts)
    {
        Describe(reason, note);
        Outcome = outcome;
        Duration = duration;
        Counts = counts.Copy();
    }
}

// The run's count per node, in the order of the chain, with the time spent in the node and how it ended; a node the run
// did not reach has no outcome.
internal sealed class RunNode
{
    public const int NodeIdMaximumLength = 64;

    private RunNode()
    {
    }

    public RunNode(Guid runId, string nodeId, int position, RunCounts counts, TimeSpan duration, RunOutcome? outcome)
    {
        RunId = runId;
        NodeId = nodeId;
        Position = position;
        Counts = counts.Copy();
        Duration = duration;
        Outcome = outcome;
    }

    public Guid RunId { get; private set; }

    public string NodeId { get; private set; } = "";

    public int Position { get; private set; }

    public RunCounts Counts { get; private set; } = new();

    public TimeSpan Duration { get; private set; }

    public RunOutcome? Outcome { get; private set; }
}

// Counts of items, in total or of one node.
internal sealed class RunCounts
{
    public int Read { get; set; }

    public int Created { get; set; }

    public int Updated { get; set; }

    public int Removed { get; set; }

    public int Retired { get; set; }

    public int Recreated { get; set; }

    public int Skipped { get; set; }

    public int Failed { get; set; }

    public RunCounts Copy() => (RunCounts)MemberwiseClone();
}

internal enum RunReason
{
    Schedule,
    RunNow,
    Rebaseline,
    Retry,
}

// Succeeded: every item applied. FailedItems: the cursor moved, some items are in the retry set. Held: the guard held
// the batch (S-025). Paused: a stop paused the flow. Throttled: the throttle budget was spent. Failed: the run could not
// read its batch, or its definition cannot run; the cursor stayed.
internal enum RunOutcome
{
    Succeeded,
    FailedItems,
    Held,
    Paused,
    Throttled,
    Failed,
}

// Codes a run may note; never content.
internal static class RunNotes
{
    public const string DeltaRejected = "deltaRejected";
    public const string RemovalsHeld = "removalsHeld";
    public const string DefinitionNotRunnable = "definitionNotRunnable";

    // The target check found more events tagged as the flow's mirrors without a link than the guard allows, with the
    // run's other removals, and removed none of them (S-048).
    public const string OrphansKept = "orphansKept";
}

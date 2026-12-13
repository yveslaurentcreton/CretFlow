using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Runs;

// The in-memory state of one run, which the steps pass on: this is the flow's "Running" state, never stored, so a
// crash never leaves a flow running.
internal sealed class RunState(Guid flowId, Guid runId, RunReason reason, long startTimestamp, DateTime startedAt, CancellationToken stopping)
{
    private readonly Dictionary<string, NodeTally> _tallies = new(StringComparer.Ordinal);

    public Guid FlowId { get; } = flowId;

    // The id the run's record gets; the run progress holds it while the run is in progress.
    public Guid RunId { get; } = runId;

    public RunReason RequestedReason { get; } = reason;

    public long StartTimestamp { get; } = startTimestamp;

    public DateTime StartedAt { get; } = startedAt;

    // Cancelled when the caller cancels or the application is stopping: no new item starts once it is.
    public CancellationToken Stopping { get; } = stopping;

    public Run Run { get; set; } = null!;

    // Whether the run's row is stored: with its first saved item, or at the end.
    public bool RunSaved { get; set; }

    public FlowChain? Chain { get; set; }

    public string? CursorJson { get; set; }

    public DateTime? NextRebaselineAt { get; set; }

    public NodeRunContext Context { get; set; } = null!;

    public TriggerBatch? Batch { get; set; }

    public List<PlannedItem> Items { get; } = [];

    public int NextItemPosition { get; set; }

    public RunEnd End { get; private set; } = RunEnd.None;

    public string? EndNote { get; private set; }

    public StopReason? StopReason { get; private set; }

    public string? StoppedAt { get; private set; }

    public RunExecution? Result { get; set; }

    // The run ended before its batch was done; the steps after it only record it.
    public bool HasEnded => End is not RunEnd.None;

    // Nothing more is written: the run did not start, or it lost the lease or the application is stopping.
    public bool IsAbandoned => End is RunEnd.NotStarted or RunEnd.Interrupted;

    public RunCounts Total { get; } = new();

    // What the reconcile found and what the mass-deletion guard decided (S-025).
    public GuardState Guard { get; } = new();

    // The guard held the batch: nothing is applied, and the finish pauses the flow (REQ-028).
    public void Hold()
    {
        End = RunEnd.Held;
        EndNote = RunNotes.RemovalsHeld;
    }

    public void NotStarted(RunNotStartedReason reason)
    {
        End = RunEnd.NotStarted;
        Result = new RunExecution.NotStarted(reason);
    }

    public void Interrupt()
    {
        End = RunEnd.Interrupted;
        Result = new RunExecution.Interrupted(Run.Id);
    }

    public void Fail(string note)
    {
        End = RunEnd.Failed;
        EndNote = note;
    }

    public void Stop(StopReason reason, string nodeId)
    {
        End = RunEnd.Stopped;
        StopReason = reason;
        StoppedAt = nodeId;
        EndNote = RunValues.Name(reason);
    }

    public NodeTally Tally(string nodeId)
    {
        if (!_tallies.TryGetValue(nodeId, out var tally))
        {
            tally = new NodeTally();
            _tallies[nodeId] = tally;
        }

        return tally;
    }
}

internal enum RunEnd
{
    None,
    NotStarted,
    Failed,
    Stopped,
    Interrupted,
    Held,
}

// The counts and the time of one node in one run.
internal sealed class NodeTally
{
    public RunCounts Counts { get; } = new();

    public TimeSpan Duration { get; set; }

    public bool Reached { get; set; }
}

internal sealed record ChainNode(string Id, Guid ConnectionId, JsonElement Settings, INodeType Type);

// The flow's linear chain as the run executes it: its trigger, its processors in order and its action.
internal sealed record FlowChain(ChainNode Trigger, IReadOnlyList<ChainNode> Processors, ChainNode Action)
{
    public ITriggerNode TriggerNode => (ITriggerNode)Trigger.Type;

    public IActionNode ActionNode => (IActionNode)Action.Type;

    public IEnumerable<ChainNode> InOrder => [Trigger, .. Processors, Action];
}

// One item of the batch after its source key's duplicates were collapsed and it was shaped: the mirror for an upsert
// that passed every processor, FilteredOut with the processor that filtered it, the processor that threw for it with
// the code of that failure, or nothing for a removal or an unreadable item, which no processor sees.
internal sealed record PlannedItem(SourceItem Source, ShapeResult? Shape, string? FilteredBy, string? FailedAt = null, string? ErrorCode = null);

internal static class RunValues
{
    // Enum values as the API shows them and as codes are written: camel case.
    public static string Name<TEnum>(TEnum value)
        where TEnum : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    public static string SourceKeyHash(string sourceKey) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sourceKey)));

    public static string Code(string code) => code.Length <= RunItem.ErrorCodeMaximumLength ? code : code[..RunItem.ErrorCodeMaximumLength];

    // The code of an item a node threw for: the step and the exception's type, never its message, which may hold the
    // item's content.
    public static string Thrown(string step, Exception exception) => Code($"{step}.{exception.GetType().Name}");
}

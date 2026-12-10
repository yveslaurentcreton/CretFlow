using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace CretFlow.Connectors.Flows;

public interface ITriggerNode : INodeType
{
    Task<TriggerResult> ReadAsync(TriggerRequest request, INodeRunContext context, CancellationToken cancellationToken);

    // One event by its source key, for the retry set and the reconcile's confirmations.
    Task<SourceItem> ReadOneAsync(Guid connectionId, string sourceKey, INodeRunContext context, CancellationToken cancellationToken);
}

// CursorJson is what the trigger returned as TriggerBatch.NewCursor last time, or null before the first batch.
public sealed record TriggerRequest(Guid ConnectionId, JsonElement Settings, string? CursorJson, ReadMode ReadMode);

public enum ReadMode
{
    Ordinary,
    Rebaseline,
}

public abstract record TriggerResult
{
    private TriggerResult()
    {
    }

    public sealed record Read(TriggerBatch Batch) : TriggerResult;

    // The run ends at once; the cursor stays where it was.
    [SuppressMessage("Naming", "CA1716", Justification = "Stop is the contract's name; no Visual Basic code uses these types.")]
    public sealed record Stop(StopReason Reason) : TriggerResult;

    // The source could not be read for now, such as an unavailable provider after the retries: the run ends as failed
    // with the cursor unchanged, and the next run reads again.
    public sealed record Failed(string ErrorCode) : TriggerResult;
}

// The items of one read, the cursor to store once every item is applied or in the retry set, and the window the items
// were read for. A snapshot holds every event of the window, so a link inside it that the snapshot lacks is a
// candidate removal for the reconcile; SnapshotReason is set exactly when IsSnapshot is true.
public sealed record TriggerBatch(
    IReadOnlyList<SourceItem> Items,
    string NewCursor,
    bool IsSnapshot,
    SourceWindow Window,
    SnapshotReason? SnapshotReason);

// UTC instants; the end is exclusive.
public sealed record SourceWindow(DateTime StartUtc, DateTime EndUtc);

public enum SnapshotReason
{
    Scheduled,
    NoCursor,
    DeltaRejected,
}

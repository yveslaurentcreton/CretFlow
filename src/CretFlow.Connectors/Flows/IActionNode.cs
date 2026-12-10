using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace CretFlow.Connectors.Flows;

public interface IActionNode : INodeType
{
    Task<ApplyOutcome> ApplyAsync(ApplyRequest request, INodeRunContext context, CancellationToken cancellationToken);
}

// Event null means "remove"; Link null means the source key has no active link yet.
public sealed record ApplyRequest(Guid ConnectionId, JsonElement Settings, Guid FlowId, string SourceKey, MirrorEvent? Event, LinkEntry? Link);

public abstract record ApplyOutcome
{
    private ApplyOutcome()
    {
    }

    public sealed record Created(LinkEntry Link) : ApplyOutcome;

    public sealed record Updated(LinkEntry Link) : ApplyOutcome;

    // The mirror was gone or cancelled on the target and was written again under the next generation.
    public sealed record Recreated(LinkEntry Link) : ApplyOutcome;

    // The mirror is gone from the target; the executor removes the link.
    public sealed record Removed : ApplyOutcome;

    // Nothing needed writing; the link entry as it now is.
    public sealed record Unchanged(LinkEntry Link) : ApplyOutcome;

    // The item goes to the retry set with the code.
    public sealed record Failed(string ErrorCode) : ApplyOutcome;

    // The run ends at once; the cursor stays where it was.
    [SuppressMessage("Naming", "CA1716", Justification = "Stop is the contract's name; no Visual Basic code uses these types.")]
    public sealed record Stop(StopReason Reason) : ApplyOutcome;
}

// What the link store keeps of one mirror: no title, location or other content.
public sealed record LinkEntry
{
    public required string TargetId { get; init; }

    public required int Generation { get; init; }

    public required string ContentHash { get; init; }

    public string? Etag { get; init; }

    public string? ChangeKey { get; init; }

    public required DateTime StartUtc { get; init; }

    public required DateTime EndUtc { get; init; }

    public string? SeriesId { get; init; }
}

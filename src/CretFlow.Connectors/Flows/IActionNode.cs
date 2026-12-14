using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace CretFlow.Connectors.Flows;

public interface IActionNode : INodeType
{
    Task<ApplyOutcome> ApplyAsync(ApplyRequest request, INodeRunContext context, CancellationToken cancellationToken);

    // The target side of a re-baseline (S-048): every event the target holds for the flow between the two times,
    // cancelled ones included, read to the last page before anything is changed. An action without such a list answers
    // NotSupported, and the run checks nothing on its target.
    Task<TargetListing> ListTargetAsync(TargetListRequest request, INodeRunContext context, CancellationToken cancellationToken) =>
        Task.FromResult<TargetListing>(new TargetListing.NotSupported());

    // One correction the target check decided for one listed event or one link: recreate a mirror that is gone, write
    // over a mirror that was changed on the target, or remove an event of the flow that no link follows. The action
    // touches only what it proves to be the flow's own.
    Task<ApplyOutcome> CheckAsync(CheckRequest request, INodeRunContext context, CancellationToken cancellationToken) =>
        Task.FromResult<ApplyOutcome>(new ApplyOutcome.Failed(TargetCheckCodes.NotSupported));
}

// Event null means "remove"; Link null means the source key has no active link yet. FirstGeneration is the generation
// a new mirror starts at: past the generation of a mirror of the same source key that was removed earlier, so that a
// source event that comes back does not walk over the cancelled ids of its earlier mirrors (S-048).
public sealed record ApplyRequest(Guid ConnectionId, JsonElement Settings, Guid FlowId, string SourceKey, MirrorEvent? Event, LinkEntry? Link, int FirstGeneration = 0);

// UTC instants; an event that ends at StartUtc or starts at EndUtc is left out.
public sealed record TargetListRequest(Guid ConnectionId, JsonElement Settings, Guid FlowId, DateTime StartUtc, DateTime EndUtc);

public abstract record TargetListing
{
    private TargetListing()
    {
    }

    // Every page was read.
    public sealed record Complete(IReadOnlyList<TargetEvent> Events) : TargetListing;

    // The list could not be read to its end: nothing is changed.
    public sealed record Failed(string ErrorCode) : TargetListing;

    // The run ends at once, as for an apply.
    [SuppressMessage("Naming", "CA1716", Justification = "Stop is the contract's name; no Visual Basic code uses these types.")]
    public sealed record Stop(StopReason Reason) : TargetListing;

    public sealed record NotSupported : TargetListing;
}

// What the target check knows of a listed event: its id, its version, whether it is cancelled and what its tags make
// it. A cancelled event may come with its id and status only (Kind Unknown, no Etag). SourceKeyHash is the lower-case
// hexadecimal SHA-256 of the source key that a mirror's tags name. No title, location or other content.
public sealed record TargetEvent(string Id, string? Etag, bool IsCancelled, TargetEventKind Kind, string? SourceKeyHash, DateTime? StartUtc);

public enum TargetEventKind
{
    // Tagged as a mirror of this flow.
    Mirror,

    // The flow's stop marker, which the check never touches.
    Marker,

    // Without tags (a bare cancelled event), or tagged in a way no mirror of this flow is.
    Unknown,
}

public enum TargetCorrection
{
    // The linked mirror is cancelled (Listed set) or missing from the list (Listed null): written again under the next
    // generation, unless a read finds it there after all.
    Recreate,

    // The linked mirror was changed on the target: written over with the mirror the source gives.
    Overwrite,

    // An event of this flow that no link follows: deleted.
    RemoveOrphan,
}

// SourceKey, Event and Link are set for Recreate and Overwrite; Listed for Overwrite and RemoveOrphan.
public sealed record CheckRequest(
    Guid ConnectionId,
    JsonElement Settings,
    Guid FlowId,
    TargetCorrection Correction,
    TargetEvent? Listed,
    string? SourceKey,
    MirrorEvent? Event,
    LinkEntry? Link);

public static class TargetCheckCodes
{
    public const string NotSupported = "check.notSupported";
}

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

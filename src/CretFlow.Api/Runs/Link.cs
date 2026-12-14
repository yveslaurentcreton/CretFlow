using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Runs;

// One mirror of one flow: which source key it mirrors, where the mirror is on the target, the hash of what was last
// written and the mark its title carries (REQ-039). It holds ids, hashes, times and states only: no title, location,
// description or attendee (REQ-058). Loaded per item, never as a whole flow.
internal sealed class Link
{
    private Link()
    {
    }

    public Guid Id { get; private set; }

    public Guid FlowId { get; private set; }

    public string SourceKey { get; private set; } = "";

    public string TargetId { get; private set; } = "";

    public int Generation { get; private set; }

    public string ContentHash { get; private set; } = "";

    public string? Etag { get; private set; }

    public string? ChangeKey { get; private set; }

    public DateTime StartUtc { get; private set; }

    public DateTime EndUtc { get; private set; }

    public string? SeriesId { get; private set; }

    public LinkState State { get; private set; }

    // The mark the mirror's title carries, as the shape decided it; the flows list counts the unanswered ones.
    public MirrorMark Mark { get; private set; }

    // When the mass-deletion guard held this link's removal (S-025); null otherwise.
    public DateTime? HeldForRemovalAt { get; private set; }

    public DateTime LastSyncAt { get; private set; }

    public static Link Create(Guid id, Guid flowId, string sourceKey, LinkEntry entry, MirrorMark mark, DateTime now)
    {
        var link = new Link { Id = id, FlowId = flowId, SourceKey = sourceKey };
        link.Apply(entry, mark, now);
        return link;
    }

    // What the action answered for a write, or for an item it found already as it should be. The link is active again
    // and no longer held.
    public void Apply(LinkEntry entry, MirrorMark mark, DateTime now)
    {
        TargetId = entry.TargetId;
        Generation = entry.Generation;
        ContentHash = entry.ContentHash;
        Etag = entry.Etag;
        ChangeKey = entry.ChangeKey;
        StartUtc = entry.StartUtc;
        EndUtc = entry.EndUtc;
        SeriesId = entry.SeriesId;
        Mark = mark;
        State = LinkState.Active;
        HeldForRemovalAt = null;
        LastSyncAt = now;
    }

    // The mirror stays on the target and is no longer followed: an event that left the window on the past side, or a
    // held removal the owner chose to keep (S-025).
    public void Retire()
    {
        State = LinkState.Retired;
        HeldForRemovalAt = null;
    }

    // The mass-deletion guard held this link's removal (REQ-028).
    public void Hold(DateTime now) => HeldForRemovalAt = now;

    public void ReleaseHold() => HeldForRemovalAt = null;

    public LinkEntry ToEntry() => new()
    {
        TargetId = TargetId,
        Generation = Generation,
        ContentHash = ContentHash,
        Etag = Etag,
        ChangeKey = ChangeKey,
        StartUtc = StartUtc,
        EndUtc = EndUtc,
        SeriesId = SeriesId,
    };
}

// The generation of the last mirror of a source key whose link was removed (S-048): a removal deletes the link, and a
// source event that comes back (declined, then accepted) starts its new mirror at the next generation instead of
// walking over the cancelled ids of its earlier mirrors, which Google keeps. The row goes when a new link is made, with
// its flow, or 180 days after the removal (the daily retention): forgetting it is safe, the next mirror then walks from
// generation 0 again, at most up to the action's bound.
internal sealed class RemovedMirror
{
    private RemovedMirror()
    {
    }

    public RemovedMirror(Guid flowId, string sourceKey, int generation, DateTime removedAt)
    {
        FlowId = flowId;
        SourceKey = sourceKey;
        Generation = generation;
        RemovedAt = removedAt;
    }

    public Guid FlowId { get; private set; }

    public string SourceKey { get; private set; } = "";

    public int Generation { get; private set; }

    public DateTime RemovedAt { get; private set; }

    public void Removed(int generation, DateTime removedAt)
    {
        Generation = Math.Max(Generation, generation);
        RemovedAt = removedAt > RemovedAt ? removedAt : RemovedAt;
    }
}

// What the target check compares of a link, active or retired: no content, as the link holds none.
internal sealed record CheckedLink(string SourceKey, string TargetId, int Generation, string? Etag, DateTime StartUtc, DateTime EndUtc, LinkState State);

internal enum LinkState
{
    Active,
    Retired,
}

// What the reconcile and the guard need of an active link: no content, as the link holds none. IsHeld: an earlier run's
// guard held its removal, and the owner has not decided otherwise yet.
internal sealed record ActiveLink(Guid Id, string SourceKey, DateTime StartUtc, DateTime EndUtc, string? SeriesId, bool IsHeld);

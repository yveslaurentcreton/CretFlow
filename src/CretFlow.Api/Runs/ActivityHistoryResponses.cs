using System.Text.Json.Serialization;

namespace CretFlow.Api.Runs;

// The shapes of the activity history (REQ-049, REQ-080). Times are UTC; the frontend shows them in the browser's time
// zone and builds the readable sentence from the action and the changed fields (S-052). A title, and the title and
// location values of changed fields, are null once the title retention has passed (REQ-059), even before the daily job
// has cleared them.
internal sealed record ListRunsResponse(IReadOnlyList<HistoryEntry> Entries, DateTime? Next);

// One entry of the list: a run, or the runs of one flow in one clock hour (UTC) that changed, skipped and failed
// nothing.
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(RunEntry), "run")]
[JsonDerivedType(typeof(QuietEntry), "quiet")]
internal abstract record HistoryEntry;

// Outcome is the recorded outcome in camel case; "interrupted" for a run that recorded none, and "running" for the
// newest run of a flow whose run is still in progress. Items are listed only when the list is filtered by the outcome
// "failed": that run's failed items.
internal sealed record RunEntry(
    Guid Id,
    Guid FlowId,
    string FlowName,
    long FlowVersion,
    string Reason,
    string? Note,
    DateTime StartedAt,
    long? DurationMilliseconds,
    string Outcome,
    RunCountsResponse Counts,
    IReadOnlyList<RunNodeResponse> Nodes,
    IReadOnlyList<RunItemResponse>? Items) : HistoryEntry;

internal sealed record QuietEntry(Guid FlowId, string FlowName, DateTime HourStart, int Runs, DateTime LastRunAt) : HistoryEntry;

internal sealed record RunCountsResponse(int Read, int Created, int Updated, int Removed, int Retired, int Recreated, int Skipped, int Failed)
{
    public static RunCountsResponse Of(RunCounts counts) =>
        new(counts.Read, counts.Created, counts.Updated, counts.Removed, counts.Retired, counts.Recreated, counts.Skipped, counts.Failed);
}

// Outcome is null for a node the run did not reach.
internal sealed record RunNodeResponse(string NodeId, int Position, RunCountsResponse Counts, long DurationMilliseconds, string? Outcome);

// Note says why an item happened when it was not the source's own change: deletedInGoogle, editedInGoogle or orphan
// (S-048); null otherwise.
internal sealed record RunItemResponse(
    Guid Id,
    Guid RunId,
    int Position,
    DateTime RecordedAt,
    string Action,
    Guid? LinkId,
    string NodeId,
    string? Title,
    DateTime? EventStart,
    string? ErrorCode,
    string? Note,
    IReadOnlyList<RunItemFieldResponse> Fields);

// Field is time, title, location or responseState. Time is an ISO 8601 interval in UTC, or of dates for an all-day
// event; the response state its camel-case name. Before null with BeforeKept true means there was no value (a
// creation, or a location added); BeforeKept false means the value before was not kept (cleared by the retention, past
// it, or never stored), so the field does not say whether it changed. A title or location value past the retention is
// null in Before and After.
internal sealed record RunItemFieldResponse(string Field, string? Before, string? After, bool BeforeKept);

internal sealed record GetRunResponse(
    Guid Id,
    Guid FlowId,
    string FlowName,
    long FlowVersion,
    string Reason,
    string? Note,
    DateTime StartedAt,
    long? DurationMilliseconds,
    string Outcome,
    RunCountsResponse Counts,
    IReadOnlyList<RunNodeResponse> Nodes,
    IReadOnlyList<RunItemResponse> Items);

// LinkState is active, retired, or removed once the link is gone; TargetEventId is the mirror's event id on the
// target (the Google event id) while the link exists. Items are newest first.
internal sealed record LinkHistoryResponse(Guid LinkId, Guid FlowId, string LinkState, string? TargetEventId, IReadOnlyList<RunItemResponse> Items);

internal sealed record SearchRunItemsResponse(IReadOnlyList<SearchRunItemsResponse.Match> Items)
{
    internal sealed record Match(Guid FlowId, string FlowName, RunItemResponse Item);
}

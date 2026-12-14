namespace CretFlow.Api.Runs;

// One changed, skipped or failed item of a run (REQ-049): what happened, the link it concerns (without a foreign key,
// so the history outlives a removed link), the node where it ended, the SHA-256 of its source key, its title when the
// flow's detail level and the title retention allow one, its start and its error code. No sentence is stored: the
// frontend builds it from the action and the changed fields (REQ-058, REQ-059).
internal sealed class RunItem
{
    public const int ErrorCodeMaximumLength = 64;

    private RunItem()
    {
    }

    public RunItem(Guid id, Guid runId, int position, DateTime recordedAt, RunItemAction action, Guid? linkId, string nodeId, string sourceKeyHash)
    {
        Id = id;
        RunId = runId;
        Position = position;
        RecordedAt = recordedAt;
        Action = action;
        LinkId = linkId;
        NodeId = nodeId;
        SourceKeyHash = sourceKeyHash;
    }

    public Guid Id { get; private set; }

    public Guid RunId { get; private set; }

    // The order of the items within their run.
    public int Position { get; private set; }

    public DateTime RecordedAt { get; private set; }

    public RunItemAction Action { get; private set; }

    public Guid? LinkId { get; private set; }

    public string NodeId { get; private set; } = "";

    public string SourceKeyHash { get; private set; } = "";

    public string? Title { get; set; }

    public DateTime? EventStartUtc { get; set; }

    public string? ErrorCode { get; set; }

    // Why the item happened, as a code the activity screen turns into words (RunItemNotes); null for an item of the
    // source's own change.
    public string? Note { get; set; }

    public List<RunItemField> Fields { get; private set; } = [];
}

// The notes of the target check (S-048): a mirror written again after it was deleted in Google, written over after it
// was edited in Google, and an event of the flow that no link followed, removed.
internal static class RunItemNotes
{
    public const string DeletedInGoogle = "deletedInGoogle";
    public const string EditedInGoogle = "editedInGoogle";
    public const string Orphan = "orphan";
}

internal enum RunItemAction
{
    Created,
    Updated,
    Removed,
    Retired,
    Recreated,
    Skipped,
    Failed,
}

// A changed field of an item, as before and after. Time is an ISO 8601 interval in UTC ("2026-12-14T10:00:00Z/
// 2026-12-14T10:30:00Z", or dates for an all-day event); the response state is its camel-case name; title and
// location are content and follow the title retention (REQ-059). A creation has no before. BeforeKept is false when the
// value before the change was not kept: the retention cleared it, titles were off when it was recorded, or the items
// that recorded it are gone; Before is then null without meaning "empty", and the field is recorded whether or not it
// changed, as the value from which later changes are recorded.
internal sealed class RunItemField
{
    private RunItemField()
    {
    }

    public RunItemField(RunItemFieldName field, string? before, string? after, bool beforeKept = true)
    {
        Field = field;
        Before = before;
        After = after;
        BeforeKept = beforeKept;
    }

    public Guid RunItemId { get; private set; }

    public RunItemFieldName Field { get; private set; }

    public string? Before { get; set; }

    public string? After { get; set; }

    public bool BeforeKept { get; private set; } = true;
}

internal enum RunItemFieldName
{
    Time,
    Title,
    Location,
    ResponseState,
}

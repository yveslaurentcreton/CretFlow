namespace CretFlow.Api.Runs;

// An item of a flow that failed and is tried again later (REQ-042): which source key, what the run tried to do, how
// often it failed, when to try next, the last error code, and the event's start when the run knew it (the attention
// item of S-026 names the event's date). One per flow and source key.
internal sealed class RetryItem
{
    public static readonly TimeSpan FirstBackoff = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan MaximumBackoff = TimeSpan.FromHours(1);

    // The failure that abandons the item: it is not tried again until the owner asks (REQ-042).
    public const int MaximumAttempts = 8;

    private RetryItem()
    {
    }

    public Guid Id { get; private set; }

    public Guid FlowId { get; private set; }

    public string SourceKey { get; private set; } = "";

    public RetryOperation Operation { get; private set; }

    public int Attempts { get; private set; }

    public DateTime NextAttemptAt { get; private set; }

    public string LastErrorCode { get; private set; } = "";

    public DateTime? EventStartUtc { get; private set; }

    // Set at the eighth failure; an abandoned item waits for the owner.
    public bool Abandoned { get; private set; }

    public static RetryItem Create(Guid id, Guid flowId, string sourceKey, RetryOperation operation, string errorCode, DateTime? eventStartUtc, DateTime now)
    {
        var item = new RetryItem { Id = id, FlowId = flowId, SourceKey = sourceKey };
        item.RecordFailure(operation, errorCode, eventStartUtc, now);
        return item;
    }

    // One more failed attempt: the next one after 1 minute, doubling, at most 1 hour. The eighth abandons the item.
    public void RecordFailure(RetryOperation operation, string errorCode, DateTime? eventStartUtc, DateTime now)
    {
        Operation = operation;
        LastErrorCode = errorCode;
        EventStartUtc = eventStartUtc ?? EventStartUtc;
        Attempts++;
        NextAttemptAt = now + Backoff(Attempts);
        Abandoned = Abandoned || Attempts >= MaximumAttempts;
    }

    // The owner asked to try again: from attempt 0, due now.
    public void Reset(DateTime now)
    {
        Attempts = 0;
        NextAttemptAt = now;
        Abandoned = false;
    }

    public static TimeSpan Backoff(int attempts)
    {
        var minutes = FirstBackoff.TotalMinutes * Math.Pow(2, Math.Clamp(attempts, 1, 31) - 1);
        return TimeSpan.FromMinutes(Math.Min(minutes, MaximumBackoff.TotalMinutes));
    }
}

// What the failed item was: a write of a mirror, a removal of one, or a confirmation read of the source that failed.
internal enum RetryOperation
{
    Upsert,
    Remove,
    Read,
}

namespace CretFlow.Connectors.Microsoft365.Graph;

// What a delta request answered. The links are opaque sync state and the events private content: ToString shows
// neither.
public abstract record GraphDeltaAnswer
{
    private GraphDeltaAnswer()
    {
    }

    // One page: never both links, and always one of them.
    public sealed record Page(IReadOnlyList<GraphEvent> Events, IReadOnlyList<string> RemovedIds, GraphLink? NextLink, GraphLink? DeltaLink) : GraphDeltaAnswer
    {
        public override string ToString() => $"{nameof(Page)} {{ Events = {Events.Count}, RemovedIds = {RemovedIds.Count}, HasNextLink = {NextLink is not null}, HasDeltaLink = {DeltaLink is not null} }}";
    }

    // The round's state is gone, on FollowAsync only: any 4xx there other than 401, 403, 408 and 429 (410 and
    // syncStateNotFound among them), or a link CretFlow does not follow (Status 0, Code linkRefused, without a request).
    // The caller starts a new round.
    public sealed record SyncStateRejected(int Status, string? Code) : GraphDeltaAnswer;

    // StartRoundAsync was refused: a 4xx other than 401, 403, 408 and 429 on the first request of a round, where no
    // state exists to reject. Starting the round again would be refused again.
    public sealed record Refused(int Status, string? Code) : GraphDeltaAnswer;

    public sealed record Unauthorized : GraphDeltaAnswer;

    public sealed record Forbidden(string? Code) : GraphDeltaAnswer;

    // 429, or 503 with Retry-After; the resilience handler does not repeat it, the caller waits.
    public sealed record Throttled(TimeSpan RetryAfter) : GraphDeltaAnswer;

    // Another 5xx or a timeout after the handler's retries, no answer, or an answer CretFlow could not read.
    public sealed record Unavailable(string Cause) : GraphDeltaAnswer;
}

// What a read of one event answered.
public abstract record GraphEventAnswer
{
    private GraphEventAnswer()
    {
    }

    public sealed record Found(GraphEvent Event) : GraphEventAnswer;

    // 404: the event is not in the mailbox.
    public sealed record NotFound : GraphEventAnswer;

    // A 4xx other than 401, 403, 404, 408 and 429.
    public sealed record Refused(int Status, string? Code) : GraphEventAnswer;

    public sealed record Unauthorized : GraphEventAnswer;

    public sealed record Forbidden(string? Code) : GraphEventAnswer;

    public sealed record Throttled(TimeSpan RetryAfter) : GraphEventAnswer;

    public sealed record Unavailable(string Cause) : GraphEventAnswer;
}

// What a read of a series' occurrences answered.
public abstract record GraphInstancesAnswer
{
    private GraphInstancesAnswer()
    {
    }

    public sealed record Page(IReadOnlyList<GraphEvent> Events, GraphLink? NextLink) : GraphInstancesAnswer
    {
        public override string ToString() => $"{nameof(Page)} {{ Events = {Events.Count}, HasNextLink = {NextLink is not null} }}";
    }

    // 404: the series is gone, or the id is not a series.
    public sealed record NotFound : GraphInstancesAnswer;

    // A 4xx other than 401, 403, 404, 408 and 429, or a next link CretFlow does not follow (Status 0, Code linkRefused,
    // without a request).
    public sealed record Refused(int Status, string? Code) : GraphInstancesAnswer;

    public sealed record Unauthorized : GraphInstancesAnswer;

    public sealed record Forbidden(string? Code) : GraphInstancesAnswer;

    public sealed record Throttled(TimeSpan RetryAfter) : GraphInstancesAnswer;

    public sealed record Unavailable(string Cause) : GraphInstancesAnswer;
}

using System.Text;

namespace CretFlow.Connectors.Google.Events;

public enum GoogleEventStatus
{
    Confirmed,
    Tentative,
    Cancelled,
}

// An event as Google answered it. It holds what the mirror's rules need and no calendar content: no title, location or
// description. Google guarantees only the id of a deleted event in a list with showDeleted, so for a cancelled event
// ETag, UpdatedUtc, Start, End and Tags may be absent (null, or no tags); an event that is not cancelled always has
// its ETag.
public sealed record GoogleEvent(string Id, string? ETag, GoogleEventStatus Status, DateTime? UpdatedUtc, GoogleEventTime? Start, GoogleEventTime? End, IReadOnlyDictionary<string, string> Tags)
{
    public bool IsCancelled => Status == GoogleEventStatus.Cancelled;

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Id = ").Append(Id).Append(", Status = ").Append(Status);
        return true;
    }
}

// Every answer of IGoogleCalendarEventsClient, a closed set: reading what Google answered never throws, and no answer
// carries Google's own text.
public abstract record GoogleEventAnswer
{
    private protected GoogleEventAnswer()
    {
    }

    // An insert or an update was carried out; the event carries the new etag.
    public sealed record Written(GoogleEvent Event) : GoogleEventAnswer;

    // A get, cancelled events included.
    public sealed record Found(GoogleEvent Event) : GoogleEventAnswer;

    // A delete was carried out: the event is cancelled now.
    public sealed record Deleted : GoogleEventAnswer;

    // 409 on an insert: an event with this id exists, possibly cancelled.
    public sealed record AlreadyExists : GoogleEventAnswer;

    // 412: the etag of If-Match is no longer the event's.
    public sealed record PreconditionFailed : GoogleEventAnswer;

    // 404: no such event, or no such calendar.
    public sealed record NotFound : GoogleEventAnswer;

    // 410: the event was deleted already.
    public sealed record Gone : GoogleEventAnswer;

    // 429, or 403 with reason rateLimitExceeded or userRateLimitExceeded. Nothing was carried out; the caller waits.
    public sealed record RateLimited(TimeSpan? RetryAfter) : GoogleEventAnswer;

    // 403 with reason quotaExceeded: Google's calendar usage limits.
    public sealed record QuotaExceeded : GoogleEventAnswer;

    // 401: Google refused the access token.
    public sealed record Unauthorized : GoogleEventAnswer;

    // Any other 4xx, with Google's error reason when it gave a plain one.
    public sealed record Refused(int Status, string? Reason) : GoogleEventAnswer;

    // A 5xx after the handler's retries, a timeout (a 408 included), no connection, or an answer CretFlow could not
    // read. A write may have been carried out.
    public sealed record Unavailable(string Cause) : GoogleEventAnswer;
}

// One page of ListTaggedAsync; NextPageToken is null on the last page. Its text form leaves the token out, as every
// type with a token does.
public sealed record GoogleEventPage(IReadOnlyList<GoogleEvent> Events, string? NextPageToken) : GoogleEventAnswer
{
    protected override bool PrintMembers(StringBuilder builder)
    {
        builder.Append("LastPage = ").Append(NextPageToken is null);
        return true;
    }
}

namespace CretFlow.Connectors.Google.Events;

// How long a request that Google answered with a rate limit (GoogleEventAnswer.RateLimited) waits before it is sent
// again: the answer's Retry-After, or else Google's backoff, and never less than Minimum. The mirror action and the
// removal of a flow's stop marker wait the same way, each against the throttle budget of its run.
public static class GoogleRateLimitWait
{
    // The least a rate limit costs a budget, so that Retry-After: 0 without end still ends the work.
    public static readonly TimeSpan Minimum = TimeSpan.FromSeconds(1);

    // Google's backoff for a rate limit without Retry-After: 1 s, doubling, at most 64 s, with up to a second of jitter.
    public static readonly TimeSpan MaximumBackoff = TimeSpan.FromSeconds(64);

    // The backoff after the given number of earlier backoffs of the same work.
    public static TimeSpan Backoff(int earlierBackoffs)
    {
        var doubled = TimeSpan.FromSeconds(Math.Pow(2, Math.Min(earlierBackoffs, 6)));
        var jittered = doubled + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 1000));
        return jittered > MaximumBackoff ? MaximumBackoff : jittered;
    }

    public static TimeSpan AtLeastMinimum(TimeSpan wait) => wait < Minimum ? Minimum : wait;
}

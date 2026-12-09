using System.Threading.RateLimiting;

namespace CretFlow.Api.Access;

// The platform's FixedWindowRateLimiter measures its window with the system clock; this one reads the
// application's TimeProvider, so the window follows the same clock as the lockout. A window starts with the
// first attempt after the previous one ended.
internal sealed class FixedWindowAttemptLimiter(int permitLimit, TimeSpan window, TimeProvider timeProvider) : RateLimiter
{
    private readonly int _permitLimit = permitLimit;
    private readonly TimeSpan _window = window;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly Lock _gate = new();
    private DateTimeOffset _windowEnd = DateTimeOffset.MinValue;
    private int _permitsUsed;

    public override TimeSpan? IdleDuration
    {
        get
        {
            lock (_gate)
            {
                var now = _timeProvider.GetUtcNow();
                return now >= _windowEnd ? now - _windowEnd : null;
            }
        }
    }

    public override RateLimiterStatistics? GetStatistics()
    {
        lock (_gate)
        {
            var available = _timeProvider.GetUtcNow() >= _windowEnd ? _permitLimit : _permitLimit - _permitsUsed;
            return new RateLimiterStatistics { CurrentAvailablePermits = available };
        }
    }

    protected override RateLimitLease AttemptAcquireCore(int permitCount)
    {
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            if (now >= _windowEnd)
            {
                _windowEnd = now + _window;
                _permitsUsed = 0;
            }

            if (_permitsUsed + permitCount > _permitLimit)
            {
                return new Lease(isAcquired: false, retryAfter: _windowEnd - now);
            }

            _permitsUsed += permitCount;
            return new Lease(isAcquired: true, retryAfter: null);
        }
    }

    protected override ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken) =>
        ValueTask.FromResult(AttemptAcquireCore(permitCount));

    private sealed class Lease(bool isAcquired, TimeSpan? retryAfter) : RateLimitLease
    {
        private readonly bool _isAcquired = isAcquired;
        private readonly TimeSpan? _retryAfter = retryAfter;

        public override bool IsAcquired => _isAcquired;

        public override IEnumerable<string> MetadataNames => _retryAfter is null ? [] : [MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            if (metadataName == MetadataName.RetryAfter.Name && _retryAfter is { } retryAfter)
            {
                metadata = retryAfter;
                return true;
            }

            metadata = null;
            return false;
        }
    }
}

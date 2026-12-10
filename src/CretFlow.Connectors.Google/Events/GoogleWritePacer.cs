namespace CretFlow.Connectors.Google.Events;

// At most 5 writes to one calendar of one connection in any second (REQ-046), because fast sequential writes to one
// calendar can trip Google's operational limits. Every insert, update and delete waits here first; reads do not. Each
// caller reserves the earliest free slot when it arrives, so concurrent writers keep their order; a wait that is
// cancelled keeps its slot, which only ever slows the next write. Slots are on the TimeProvider's timestamp, not its
// wall clock, so a clock that is set back does not hold the writes for the time it went back.
public sealed class GoogleWritePacer(TimeProvider timeProvider)
{
    public const int WritesPerSecond = 5;

    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly Dictionary<(Guid ConnectionId, string CalendarId), Queue<long>> _slots = [];
    private readonly Lock _lock = new();

    public async Task WaitForWriteAsync(Guid connectionId, string calendarId, CancellationToken cancellationToken)
    {
        var wait = Reserve(connectionId, calendarId);
        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, _timeProvider, cancellationToken);
        }
    }

    // The last five slots of a calendar, oldest first: a new one is a second after the oldest at the earliest.
    private TimeSpan Reserve(Guid connectionId, string calendarId)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetTimestamp();
            if (!_slots.TryGetValue((connectionId, calendarId), out var slots))
            {
                slots = new Queue<long>(WritesPerSecond);
                _slots[(connectionId, calendarId)] = slots;
            }

            var slot = slots.Count < WritesPerSecond ? now : Math.Max(now, slots.Dequeue() + _timeProvider.TimestampFrequency);
            slots.Enqueue(slot);
            return _timeProvider.GetElapsedTime(now, slot);
        }
    }
}

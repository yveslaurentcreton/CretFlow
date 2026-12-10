using System.Collections.Concurrent;

namespace CretFlow.Connectors.Microsoft365.Graph;

// One Graph request in flight per mailbox (REQ-046), shared by every caller: a single instance per application. A
// connection is one mailbox. The gate is held through the resilience handler's retries.
public sealed class GraphMailboxGate
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();

    public async Task<Passage> EnterAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var gate = _gates.GetOrAdd(connectionId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        return new Passage(gate);
    }

    public sealed class Passage : IDisposable
    {
        private SemaphoreSlim? _gate;

        internal Passage(SemaphoreSlim gate)
        {
            _gate = gate;
        }

        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
    }
}

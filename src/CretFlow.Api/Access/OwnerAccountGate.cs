namespace CretFlow.Api.Access;

// One step at a time on the single owner account: checking a password and counting a failure happen together, so
// attempts that arrive at once are each counted instead of losing their writes to the concurrency stamp.
internal sealed class OwnerAccountGate : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<T> RunAsync<T>(Func<Task<T>> step, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await step();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();
}

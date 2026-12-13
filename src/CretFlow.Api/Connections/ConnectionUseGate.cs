namespace CretFlow.Api.Connections;

// The writes that decide which flows use which connection run one at a time: creating a flow, saving a flow's
// definition and removing a connection. Each checks how the connections are used and writes under the gate, so none
// of them lands between another one's check and its write: no flow is left on a removed connection, and no source
// connection feeds two flows (REQ-015). One gate per process is enough, since only the instance that holds the
// instance lease works on stored data (REQ-044). Other writers of a flow or a connection, such as a run, still meet the
// version checks.
internal sealed class ConnectionUseGate : IDisposable
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    public async Task<T> RunAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        await _semaphore.WaitAsync(cancellationToken);
        try
        {
            return await work();
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public void Dispose() => _semaphore.Dispose();
}

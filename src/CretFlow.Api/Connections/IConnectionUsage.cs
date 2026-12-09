namespace CretFlow.Api.Connections;

// Whether anything still uses a connection, which keeps it from being removed. The flows of M-003 answer here;
// before them nothing uses a connection.
internal interface IConnectionUsage
{
    Task<bool> IsUsedAsync(Guid connectionId, CancellationToken cancellationToken);
}

internal sealed class NoConnectionUsage : IConnectionUsage
{
    public Task<bool> IsUsedAsync(Guid connectionId, CancellationToken cancellationToken) => Task.FromResult(false);
}

using CretFlow.Api.Data;

namespace CretFlow.Api.Connections;

// Its open attention items are resolved in the same save. A save that loses to another writer of the connection is
// tried once more on fresh data, since the owner asked for
// the removal whatever changed; a second loss answers Conflict. The check that no flow uses the connection and the
// removal are one step under the ConnectionUseGate, so a flow created or saved meanwhile cannot take the connection.
internal sealed partial class RemoveConnection(
    IConnectionRepository connections,
    IConnectionUsage usage,
    ConnectionUseGate gate,
    IUnitOfWork unitOfWork,
    AccessTokenCache accessTokens,
    ConnectionAttention attention,
    TimeProvider timeProvider,
    ILogger<RemoveConnection> logger)
{
    private readonly IConnectionRepository _connections = connections;
    private readonly IConnectionUsage _usage = usage;
    private readonly ConnectionUseGate _gate = gate;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly AccessTokenCache _accessTokens = accessTokens;
    private readonly ConnectionAttention _attention = attention;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<RemoveConnection> _logger = logger;

    public Task<RemoveConnectionOutcome> ExecuteAsync(Guid id, CancellationToken cancellationToken) =>
        _gate.RunAsync(() => RemoveTwiceAsync(id, cancellationToken), cancellationToken);

    private async Task<RemoveConnectionOutcome> RemoveTwiceAsync(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            return await RemoveAsync(id, cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
        }

        try
        {
            return await RemoveAsync(id, cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
            return new RemoveConnectionOutcome.Conflict();
        }
    }

    private async Task<RemoveConnectionOutcome> RemoveAsync(Guid id, CancellationToken cancellationToken)
    {
        var connection = await _connections.FindAsync(id, cancellationToken);
        if (connection is null)
        {
            return new RemoveConnectionOutcome.NotFound();
        }

        if (await _usage.IsUsedAsync(id, cancellationToken))
        {
            return new RemoveConnectionOutcome.InUse();
        }

        _connections.Remove(connection);
        await _attention.RemovedAsync(connection, _timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        _accessTokens.Forget(id);
        LogRemoved(_logger, id);
        return new RemoveConnectionOutcome.Removed();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Connection {ConnectionId} removed with its stored credentials")]
    private static partial void LogRemoved(ILogger logger, Guid connectionId);
}

internal abstract record RemoveConnectionOutcome
{
    private RemoveConnectionOutcome()
    {
    }

    public sealed record Removed : RemoveConnectionOutcome;

    public sealed record NotFound : RemoveConnectionOutcome;

    public sealed record InUse : RemoveConnectionOutcome;

    // Another writer saved the connection twice while it was removed.
    public sealed record Conflict : RemoveConnectionOutcome;
}

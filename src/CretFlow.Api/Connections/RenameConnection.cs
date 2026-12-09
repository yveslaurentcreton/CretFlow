using CretFlow.Api.Data;

namespace CretFlow.Api.Connections;

// Only the label: provider settings change through a re-authorization, so a failed attempt cannot break a working
// connection. A save that loses to another writer of the connection is tried once more on fresh data, since only the
// label changes; a second loss answers Conflict.
internal sealed partial class RenameConnection(IConnectionRepository connections, IUnitOfWork unitOfWork, ILogger<RenameConnection> logger)
{
    private readonly IConnectionRepository _connections = connections;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly ILogger<RenameConnection> _logger = logger;

    public async Task<RenameConnectionOutcome> ExecuteAsync(Guid id, RenameConnectionRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return await RenameAsync(id, request, cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
        }

        try
        {
            return await RenameAsync(id, request, cancellationToken);
        }
        catch (ConcurrentUpdateException)
        {
            _unitOfWork.DiscardChanges();
            return new RenameConnectionOutcome.Conflict();
        }
    }

    private async Task<RenameConnectionOutcome> RenameAsync(Guid id, RenameConnectionRequest request, CancellationToken cancellationToken)
    {
        var connection = await _connections.FindAsync(id, cancellationToken);
        if (connection is null)
        {
            return new RenameConnectionOutcome.NotFound();
        }

        if (await _connections.FindByLabelAsync(request.Label, cancellationToken) is { } existing && existing.Id != id)
        {
            return new RenameConnectionOutcome.DuplicateLabel(existing);
        }

        connection.Rename(request.Label);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogRenamed(_logger, id);
        return new RenameConnectionOutcome.Renamed();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Connection {ConnectionId} renamed")]
    private static partial void LogRenamed(ILogger logger, Guid connectionId);
}

internal abstract record RenameConnectionOutcome
{
    private RenameConnectionOutcome()
    {
    }

    public sealed record Renamed : RenameConnectionOutcome;

    public sealed record NotFound : RenameConnectionOutcome;

    public sealed record DuplicateLabel(Connection Existing) : RenameConnectionOutcome;

    // Another writer saved the connection twice while it was renamed.
    public sealed record Conflict : RenameConnectionOutcome;
}

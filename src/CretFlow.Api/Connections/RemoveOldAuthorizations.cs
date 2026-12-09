using CretFlow.Api.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Connections;

// A pending authorization is kept for 24 hours, so a second use can be told from an unknown state, and then deleted.
internal sealed partial class RemoveOldAuthorizations(
    IPendingAuthorizationRepository pendingAuthorizations,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    ILogger<RemoveOldAuthorizations> logger)
{
    private readonly IPendingAuthorizationRepository _pendingAuthorizations = pendingAuthorizations;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<RemoveOldAuthorizations> _logger = logger;

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        var createdUpTo = _timeProvider.GetUtcNow().UtcDateTime - PendingAuthorization.Retention;
        var old = await _pendingAuthorizations.ListCreatedUpToAsync(createdUpTo, cancellationToken);
        if (old.Count == 0)
        {
            return;
        }

        foreach (var pending in old)
        {
            _pendingAuthorizations.Remove(pending);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogRemoved(_logger, old.Count);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} pending authorizations older than 24 hours were deleted")]
    private static partial void LogRemoved(ILogger logger, int count);
}

// Deletes old pending authorizations every hour, while this instance holds the instance lease.
internal sealed partial class OldAuthorizationsCleanup(
    IServiceScopeFactory scopes,
    InstanceLeaseHolder lease,
    TimeProvider timeProvider,
    ILogger<OldAuthorizationsCleanup> logger) : PeriodicBackgroundService(Interval, timeProvider)
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopes = scopes;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly ILogger<OldAuthorizationsCleanup> _logger = logger;

    protected override Task OnStartedAsync(CancellationToken stoppingToken) => RemoveAsync(stoppingToken);

    protected override Task OnTickAsync(CancellationToken stoppingToken) => RemoveAsync(stoppingToken);

    private async Task RemoveAsync(CancellationToken cancellationToken)
    {
        if (!_lease.IsHeld)
        {
            return;
        }

        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<RemoveOldAuthorizations>().ExecuteAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is SqliteException or DbUpdateException or ConcurrentUpdateException)
        {
            LogFailed(_logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Old pending authorizations could not be deleted; the next hour tries again")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}

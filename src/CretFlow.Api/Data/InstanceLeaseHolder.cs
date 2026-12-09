using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Data;

internal sealed partial class InstanceLeaseHolder(
    IDbContextFactory<CretFlowDbContext> contextFactory,
    TimeProvider timeProvider,
    ILogger<InstanceLeaseHolder> logger)
{
    public static readonly TimeSpan RenewalInterval = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(2);

    private readonly IDbContextFactory<CretFlowDbContext> _contextFactory = contextFactory;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<InstanceLeaseHolder> _logger = logger;
    private readonly string _holder = Guid.NewGuid().ToString("N");
    private long _heldUntilTicks;
    private bool? _lastAttemptSucceeded;

    public bool IsHeld => UtcNow.Ticks < Interlocked.Read(ref _heldUntilTicks);

    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    public async Task TakeOrRenewAsync(CancellationToken cancellationToken)
    {
        var now = UtcNow;
        var expiresAt = now + Duration;
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            var updated = await context.InstanceLeases
                .Where(lease => lease.Id == InstanceLease.SingleRowId && (lease.Holder == _holder || lease.ExpiresAtUtc <= now))
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(lease => lease.Holder, _holder)
                        .SetProperty(lease => lease.ExpiresAtUtc, expiresAt),
                    cancellationToken);
            RecordAttempt(taken: updated == 1, expiresAt);
        }
        catch (SqliteException exception)
        {
            LogRenewalFailed(_logger, exception);
        }
    }

    public async Task ReleaseAsync(CancellationToken cancellationToken)
    {
        if (!IsHeld)
        {
            return;
        }

        Interlocked.Exchange(ref _heldUntilTicks, 0);
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            await context.InstanceLeases
                .Where(lease => lease.Id == InstanceLease.SingleRowId && lease.Holder == _holder)
                .ExecuteUpdateAsync(setters => setters.SetProperty(lease => lease.ExpiresAtUtc, DateTime.UnixEpoch), cancellationToken);
            LogReleased(_logger);
        }
        catch (SqliteException exception)
        {
            LogReleaseFailed(_logger, exception);
        }
    }

    private void RecordAttempt(bool taken, DateTime expiresAt)
    {
        Interlocked.Exchange(ref _heldUntilTicks, taken ? expiresAt.Ticks : 0);
        if (_lastAttemptSucceeded == taken)
        {
            return;
        }

        _lastAttemptSucceeded = taken;
        if (taken)
        {
            LogTaken(_logger, expiresAt);
        }
        else
        {
            LogHeldElsewhere(_logger);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "This instance holds the instance lease until {ExpiresAtUtc:O}")]
    private static partial void LogTaken(ILogger logger, DateTime expiresAtUtc);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Another instance holds the instance lease on this data directory; this instance is not ready")]
    private static partial void LogHeldElsewhere(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The instance lease could not be taken or renewed")]
    private static partial void LogRenewalFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The instance lease could not be released; it expires by itself")]
    private static partial void LogReleaseFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "The instance lease was released")]
    private static partial void LogReleased(ILogger logger);
}

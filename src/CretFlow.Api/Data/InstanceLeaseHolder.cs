using System.Diagnostics.CodeAnalysis;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Data;

[SuppressMessage("Design", "CA1001", Justification = "The gate is never disposed; see the field.")]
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
    // Never disposed: a stop that outlasts the host's shutdown timeout is still releasing when the container disposes
    // its singletons, and a SemaphoreSlim whose wait handle is never used holds nothing that needs disposing.
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _heldUntilTicks;
    private bool? _lastAttemptSucceeded;
    private bool _released;

    public bool IsHeld => UtcNow.Ticks < Interlocked.Read(ref _heldUntilTicks);

    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    public async Task TakeOrRenewAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_released)
            {
                return;
            }

            var now = UtcNow;
            var expiresAt = now + Duration;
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
        finally
        {
            _gate.Release();
        }
    }

    // Releases once. It waits for a renewal in flight, and no renewal takes the lease again afterwards.
    // A release that cannot be done is logged, never thrown: the lease then expires by itself.
    public async Task ReleaseAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _gate.WaitAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
        {
            LogReleaseFailed(_logger, exception);
            return;
        }

        try
        {
            if (_released)
            {
                return;
            }

            _released = true;
            var wasHeld = IsHeld;
            Interlocked.Exchange(ref _heldUntilTicks, 0);
            if (!wasHeld)
            {
                return;
            }

            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            await context.InstanceLeases
                .Where(lease => lease.Id == InstanceLease.SingleRowId && lease.Holder == _holder)
                .ExecuteUpdateAsync(setters => setters.SetProperty(lease => lease.ExpiresAtUtc, DateTime.UnixEpoch), cancellationToken);
            LogReleased(_logger);
        }
        catch (Exception exception) when (exception is SqliteException or OperationCanceledException or ObjectDisposedException)
        {
            LogReleaseFailed(_logger, exception);
        }
        finally
        {
            _gate.Release();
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

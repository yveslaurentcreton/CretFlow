using Microsoft.Data.Sqlite;

namespace CretFlow.Api.Data;

internal sealed partial class DailyBackupService(
    DatabaseBackup backup,
    InstanceLeaseHolder lease,
    TimeProvider timeProvider,
    ILogger<DailyBackupService> logger) : PeriodicBackgroundService(CheckInterval, timeProvider)
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);

    private readonly DatabaseBackup _backup = backup;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly ILogger<DailyBackupService> _logger = logger;

    // The first check runs right after the start, then one every hour.
    protected override Task OnStartedAsync(CancellationToken stoppingToken)
    {
        BackUpIfDue();
        return Task.CompletedTask;
    }

    protected override Task OnTickAsync(CancellationToken stoppingToken)
    {
        BackUpIfDue();
        return Task.CompletedTask;
    }

    private void BackUpIfDue()
    {
        if (!_lease.IsHeld)
        {
            return;
        }

        try
        {
            _backup.BackUpDailyIfDue();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SqliteException)
        {
            LogDailyBackupFailed(_logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The daily database backup failed")]
    private static partial void LogDailyBackupFailed(ILogger logger, Exception exception);
}

using Microsoft.Data.Sqlite;

namespace CretFlow.Api.Data;

internal sealed partial class DailyBackupService(
    DatabaseBackup backup,
    InstanceLeaseHolder lease,
    TimeProvider timeProvider,
    ILogger<DailyBackupService> logger) : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);

    private readonly DatabaseBackup _backup = backup;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<DailyBackupService> _logger = logger;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        using var timer = new PeriodicTimer(CheckInterval, _timeProvider);
        do
        {
            BackUpIfDue();
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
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

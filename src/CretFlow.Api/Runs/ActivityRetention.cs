using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Runs;

// The retention of the activity history (REQ-059) and of earlier flow versions:
// - titles, and the title and location values of changed fields, of items recorded longer ago than the title retention
//   of FlowDefaults are cleared, a cleared before marked as not kept; the rest of the item stays, its changed times and
//   response states included; the connections' secure_delete overwrites what is cleared or deleted, and a truncating
//   checkpoint at the end removes the earlier copies from the write-ahead log;
// - runs that started more than 180 days ago are deleted with their nodes, items and changed fields;
// - an earlier flow version is deleted 180 days after the version that replaced it was saved. Every run that executed
//   it started before then, so no stored run refers to it any more (decided in S-028);
// - the generation a removal kept of its mirror (S-048) is forgotten 180 days after the removal: a source event that
//   comes back later starts its mirror from generation 0 again, which is safe, so the table holds only recent removals.
// Each step is one statement of its own, so a run that writes meanwhile waits on SQLite's lock rather than losing.
internal sealed partial class ApplyActivityRetention(
    CretFlowDbContext database,
    IRunRepository runs,
    InstanceLeaseHolder lease,
    TimeProvider timeProvider,
    ILogger<ApplyActivityRetention> logger)
{
    public static readonly TimeSpan RunRetention = TimeSpan.FromDays(FlowDefaults.RunRetentionDays);

    public static readonly TimeSpan RemovedMirrorRetention = TimeSpan.FromDays(180);

    private const string CheckpointSql = "PRAGMA wal_checkpoint(TRUNCATE);";
    private const int CheckpointTimeoutSeconds = 1;
    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;

    private readonly CretFlowDbContext _database = database;
    private readonly IRunRepository _runs = runs;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<ApplyActivityRetention> _logger = logger;

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var titlesBefore = now.AddDays(-await _runs.TitleRetentionDaysAsync(cancellationToken));
        var runsBefore = now - RunRetention;

        if (!_lease.IsHeld)
        {
            return;
        }

        var titles = await _database.RunItems
            .Where(item => item.RecordedAt < titlesBefore && item.Title != null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Title, (string?)null), cancellationToken);
        var fields = await _database.Set<RunItemField>()
            .Where(field => (field.Field == RunItemFieldName.Title || field.Field == RunItemFieldName.Location)
                && (field.Before != null || field.After != null)
                && _database.RunItems.Any(item => item.Id == field.RunItemId && item.RecordedAt < titlesBefore))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(field => field.Before, (string?)null)
                    .SetProperty(field => field.After, (string?)null)
                    .SetProperty(field => field.BeforeKept, field => field.Before == null && field.BeforeKept),
                cancellationToken);

        if (!_lease.IsHeld)
        {
            return;
        }

        // The nodes, items and fields go with their run: the foreign keys cascade.
        var removedRuns = await _database.Runs.Where(run => run.StartedAt < runsBefore).ExecuteDeleteAsync(cancellationToken);

        if (!_lease.IsHeld)
        {
            return;
        }

        var versions = await _database.FlowVersions
            .Where(version =>
                _database.FlowVersions.Any(next => next.FlowId == version.FlowId && next.Version == version.Version + 1 && next.SavedAt < runsBefore)
                || _database.Flows.Any(flow => flow.Id == version.FlowId && flow.DefinitionVersion == version.Version + 1 && flow.DefinitionSavedAt < runsBefore))
            .ExecuteDeleteAsync(cancellationToken);

        if (!_lease.IsHeld)
        {
            return;
        }

        var removedBefore = now - RemovedMirrorRetention;
        var generations = await _database.RemovedMirrors.Where(removed => removed.RemovedAt < removedBefore).ExecuteDeleteAsync(cancellationToken);

        if (titles + fields + removedRuns + versions + generations > 0)
        {
            LogApplied(_logger, titles, fields, removedRuns, versions, generations);
        }

        await EmptyWriteAheadLogAsync(cancellationToken);
    }

    // secure_delete overwrites what the job removed in the newest copy of each page, but the write-ahead log keeps the
    // earlier copies, and the database file keeps them until a checkpoint writes the new ones back. A truncating
    // checkpoint does both and empties the log. Best effort, every day, whether or not this run removed anything: a
    // reader that still holds an older snapshot keeps it from finishing, and the job neither waits for that reader nor
    // fails; the next run tries again.
    private async Task EmptyWriteAheadLogAsync(CancellationToken cancellationToken)
    {
        await _database.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = _database.Database.GetDbConnection().CreateCommand();
            command.CommandText = CheckpointSql;
            command.CommandTimeout = CheckpointTimeoutSeconds;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken) && reader.GetInt64(0) != 0)
            {
                LogCheckpointBusy(_logger);
            }
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode is SqliteBusy or SqliteLocked)
        {
            LogCheckpointBusy(_logger);
        }
        finally
        {
            await _database.Database.CloseConnectionAsync();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Activity retention: a reader kept the write-ahead log from being emptied; the next run tries again")]
    private static partial void LogCheckpointBusy(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Activity retention: {Titles} titles and {Fields} title or location values cleared, {Runs} runs, {Versions} earlier flow versions and {Generations} kept generations of removed mirrors deleted")]
    private static partial void LogApplied(ILogger logger, int titles, int fields, int runs, int versions, int generations);
}

// Applies the retention once a day, while this instance holds the instance lease.
internal sealed partial class ActivityRetentionService(
    IServiceScopeFactory scopes,
    InstanceLeaseHolder lease,
    TimeProvider timeProvider,
    ILogger<ActivityRetentionService> logger) : PeriodicBackgroundService(Interval, timeProvider)
{
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private readonly IServiceScopeFactory _scopes = scopes;
    private readonly InstanceLeaseHolder _lease = lease;
    private readonly ILogger<ActivityRetentionService> _logger = logger;

    protected override Task OnStartedAsync(CancellationToken stoppingToken) => ApplyAsync(stoppingToken);

    protected override Task OnTickAsync(CancellationToken stoppingToken) => ApplyAsync(stoppingToken);

    private async Task ApplyAsync(CancellationToken cancellationToken)
    {
        if (!_lease.IsHeld)
        {
            return;
        }

        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ApplyActivityRetention>().ExecuteAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is SqliteException or DbUpdateException)
        {
            LogFailed(_logger, exception.GetType().FullName);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The activity retention could not be applied ({ExceptionType}); the next day tries again")]
    private static partial void LogFailed(ILogger logger, string? exceptionType);
}

internal static class ActivityHistoryServiceCollectionExtensions
{
    public static IServiceCollection AddActivityHistory(this IServiceCollection services)
    {
        services.AddScoped<ReadActivityHistory>();
        services.AddScoped<ApplyActivityRetention>();
        services.AddHostedService<ActivityRetentionService>();
        return services;
    }
}

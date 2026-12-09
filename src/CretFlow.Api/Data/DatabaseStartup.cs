using Microsoft.Extensions.Options;

namespace CretFlow.Api.Data;

internal sealed class DatabaseStartup(DatabaseMigrator migrator, IOptions<DataOptions> options) : IHostedService
{
    private readonly DatabaseMigrator _migrator = migrator;
    private readonly IOptions<DataOptions> _options = options;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        CreateDirectories();
        if (_options.Value.MigrateOnStart())
        {
            await _migrator.MigrateAsync(cancellationToken);
            return;
        }

        var state = await _migrator.ReadStateAsync(cancellationToken);
        DatabaseMigrator.EnsureMigratable(state);
        if (state.PendingMigrations.Count > 0)
        {
            throw new DatabaseStartException(
                $"The database needs {state.PendingMigrations.Count} migrations and {DataOptions.MigrateOnStartVariable} is false. "
                + "Run the command `migrate` first, then start again.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private void CreateDirectories()
    {
        string[] directories = [Path.GetDirectoryName(_options.Value.DatabasePath())!, _options.Value.BackupsDirectory(), _options.Value.FullKeysDirectory()];
        foreach (var directory in directories)
        {
            try
            {
                Directory.CreateDirectory(directory);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new DatabaseStartException($"The directory {directory} cannot be created: {exception.Message}", exception);
            }
        }
    }
}

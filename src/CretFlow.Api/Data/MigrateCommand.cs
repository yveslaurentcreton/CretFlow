namespace CretFlow.Api.Data;

internal sealed class MigrateCommand(DatabaseMigrator migrator)
{
    public const string Name = "migrate";
    private const string ReleaseLockOption = "--release-lock";

    private readonly DatabaseMigrator _migrator = migrator;

    public async Task<int> RunAsync(IReadOnlyList<string> arguments, TextReader input, TextWriter output, CancellationToken cancellationToken) =>
        arguments switch
        {
            [] => await MigrateAsync(output, cancellationToken),
            [ReleaseLockOption] => await ReleaseLockAsync(input, output, cancellationToken),
            _ => await WriteUsageAsync(output),
        };

    private async Task<int> MigrateAsync(TextWriter output, CancellationToken cancellationToken)
    {
        try
        {
            var applied = await _migrator.MigrateAsync(cancellationToken);
            await output.WriteLineAsync(applied == 0 ? "The database is up to date." : $"Applied {applied} migrations.");
            return 0;
        }
        catch (DatabaseStartException exception)
        {
            await output.WriteLineAsync(exception.Message);
            return 1;
        }
    }

    private async Task<int> ReleaseLockAsync(TextReader input, TextWriter output, CancellationToken cancellationToken)
    {
        var state = await _migrator.ReadStateAsync(cancellationToken);
        if (!state.HasMigrationLock)
        {
            await output.WriteLineAsync("The database holds no migration lock.");
            return 0;
        }

        await output.WriteLineAsync("The database holds a migration lock. Remove it only when no other CretFlow process is running.");
        await output.WriteAsync("Type yes to remove the lock: ");
        var answer = await input.ReadLineAsync(cancellationToken);
        if (!string.Equals(answer?.Trim(), "yes", StringComparison.OrdinalIgnoreCase))
        {
            await output.WriteLineAsync("The lock was kept.");
            return 1;
        }

        await _migrator.ReleaseLockAsync(cancellationToken);
        await output.WriteLineAsync("The migration lock was removed. Start CretFlow, or run `migrate`, to apply the migrations.");
        return 0;
    }

    private static async Task<int> WriteUsageAsync(TextWriter output)
    {
        await output.WriteLineAsync($"Usage: {Name} [{ReleaseLockOption}]");
        return 2;
    }
}

using CretFlow.Api.Data;

namespace CretFlow.Api.Access;

// Recovery without mail: run inside the container, it sets a new password and ends every session.
internal sealed partial class ResetPasswordCommand(OwnerUserManager userManager, DatabaseMigrator migrator, ILogger<ResetPasswordCommand> logger)
{
    public const string Name = "reset-password";

    private readonly OwnerUserManager _userManager = userManager;
    private readonly DatabaseMigrator _migrator = migrator;
    private readonly ILogger<ResetPasswordCommand> _logger = logger;

    public async Task<int> RunAsync(IReadOnlyList<string> arguments, TextReader input, TextWriter output, CancellationToken cancellationToken)
    {
        if (arguments.Count > 0)
        {
            await output.WriteLineAsync($"Usage: {Name}");
            return 2;
        }

        var state = await _migrator.ReadStateAsync(cancellationToken);
        if (state.PendingMigrations.Count > 0 || state.UnknownMigrations.Count > 0 || state.HasMigrationLock)
        {
            await output.WriteLineAsync("The database is not at this version's schema. Start CretFlow, or run `migrate`, first.");
            return 1;
        }

        var owner = await _userManager.FindOwnerAsync();
        if (owner is null)
        {
            await output.WriteLineAsync("CretFlow has no owner yet. Open CretFlow in the browser to create the owner account.");
            return 1;
        }

        await output.WriteAsync($"New password for {owner.UserName} (at least {OwnerUser.PasswordMinimumLength} characters): ");
        var password = await input.ReadLineAsync(cancellationToken);
        await output.WriteAsync("Repeat the new password: ");
        var repeated = await input.ReadLineAsync(cancellationToken);
        if (password is null || repeated is null || password != repeated)
        {
            await output.WriteLineAsync("The passwords do not match. Nothing was changed.");
            return 1;
        }

        var replaced = await _userManager.ReplacePasswordAsync(owner, password);
        if (!replaced.Succeeded)
        {
            await output.WriteLineAsync($"The password was not accepted: {string.Join(" ", replaced.Errors.Select(error => error.Description))} Nothing was changed.");
            return 1;
        }

        LogPasswordReset(_logger);
        await output.WriteLineAsync("The password was changed and every session has ended. Sign in with the new password.");
        return 0;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The owner's password was reset from the command line; every session ends")]
    private static partial void LogPasswordReset(ILogger logger);
}

using CretFlow.Api.Access;
using CretFlow.Api.Data;

namespace CretFlow.Api;

// The arguments the application takes, checked before any host is built (S-056). Without a command it starts the
// server, and the host reads settings from the command line as ASP.NET Core does: key=value, with or without a leading
// "--", "-" or "/", and "--key value" or "/key value"; the in-memory test host passes its settings so. The commands
// healthcheck, migrate and reset-password each check their own arguments. Anything the host would ignore, such as
// --help, a word without "=" or a switch without its value, would start the server as if it were not there; it stops
// the application with a message instead.
internal static class CommandLine
{
    public const int UsageExitCode = 2;

    // The first argument the application does not know, or null when it knows them all.
    public static string? UnknownArgument(IReadOnlyList<string> args)
    {
        switch (args)
        {
            case [HealthCheckCommand.Name]:
            case [MigrateCommand.Name or ResetPasswordCommand.Name, ..]:
                return null;
            case [HealthCheckCommand.Name, var extra, ..]:
                return extra;
        }

        for (var index = 0; index < args.Count; index++)
        {
            var argument = args[index];
            if (argument.Contains('='))
            {
                continue;
            }

            // A switch of two dashes or a slash takes the next argument as its value, whatever that is; one dash takes none.
            if ((argument.StartsWith("--", StringComparison.Ordinal) || argument.StartsWith('/')) && index + 1 < args.Count)
            {
                index++;
                continue;
            }

            return argument;
        }

        return null;
    }

    public static string Refusal(string argument) =>
        $"Unknown argument: {argument}{Environment.NewLine}Run CretFlow without arguments to start it, or with one of its commands: {HealthCheckCommand.Name}, {MigrateCommand.Name} [--release-lock], {ResetPasswordCommand.Name}. Its settings come from CRETFLOW_ environment variables.";
}

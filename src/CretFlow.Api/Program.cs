using CretFlow.Api;
using CretFlow.Api.Access;
using CretFlow.Api.Data;

// An argument the application does not know starts nothing: it is named, with the commands there are.
if (CommandLine.UnknownArgument(args) is { } unknown)
{
    await Console.Error.WriteLineAsync(CommandLine.Refusal(unknown));
    return CommandLine.UsageExitCode;
}

if (args is [HealthCheckCommand.Name])
{
    return await HealthCheckCommand.RunAsync(Environment.GetEnvironmentVariable(HealthCheckCommand.PortsVariable), CancellationToken.None);
}

var command = args is [MigrateCommand.Name or ResetPasswordCommand.Name, ..] ? args[0] : null;
var builder = WebApplication.CreateBuilder(command is null ? args : []);
builder.AddCretFlow();
await using var app = builder.Build();

switch (command)
{
    case MigrateCommand.Name:
        var migrate = app.Services.GetRequiredService<MigrateCommand>();
        return await migrate.RunAsync(args[1..], Console.In, Console.Out, CancellationToken.None);
    case ResetPasswordCommand.Name:
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var resetPassword = scope.ServiceProvider.GetRequiredService<ResetPasswordCommand>();
            using var input = new HiddenConsoleInput();
            return await resetPassword.RunAsync(args[1..], input, Console.Out, CancellationToken.None);
        }
}

app.MapCretFlow();
return await app.RunCretFlowAsync();

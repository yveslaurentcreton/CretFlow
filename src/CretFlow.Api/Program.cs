using CretFlow.Api;
using CretFlow.Api.Data;

var isMigrateCommand = args is [MigrateCommand.Name, ..];
var builder = WebApplication.CreateBuilder(isMigrateCommand ? [] : args);
builder.AddCretFlow();
await using var app = builder.Build();

if (isMigrateCommand)
{
    var command = app.Services.GetRequiredService<MigrateCommand>();
    return await command.RunAsync(args[1..], Console.In, Console.Out, CancellationToken.None);
}

app.MapCretFlow();
return await app.RunCretFlowAsync();

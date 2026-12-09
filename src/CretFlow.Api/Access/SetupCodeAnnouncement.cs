namespace CretFlow.Api.Access;

// Runs after the database start. While no owner exists it writes the setup code to the log, in a category of its
// own that the telemetry log pipeline leaves out, so the code reaches standard output and nothing else.
internal sealed partial class SetupCodeAnnouncement(IServiceScopeFactory scopes, SetupCode setupCode, ILoggerFactory loggerFactory) : IHostedService
{
    public const string LogCategory = "CretFlow.SetupCode";

    private readonly IServiceScopeFactory _scopes = scopes;
    private readonly SetupCode _setupCode = setupCode;
    private readonly ILogger _logger = loggerFactory.CreateLogger(LogCategory);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<OwnerUserManager>();
        if (await userManager.FindOwnerAsync() is not null)
        {
            _setupCode.Retire();
            return;
        }

        LogSetupCode(_logger, _setupCode.Display);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Setup code: {SetupCode}. CretFlow has no owner yet; enter this code on the first-start screen to create the owner account. It is valid until the owner exists or CretFlow restarts.")]
    private static partial void LogSetupCode(ILogger logger, string setupCode);
}

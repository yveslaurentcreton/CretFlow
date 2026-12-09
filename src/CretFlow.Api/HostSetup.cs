using CretFlow.Api.Data;
using CretFlow.Api.Settings;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CretFlow.Api;

internal static partial class HostSetup
{
    public static WebApplicationBuilder AddCretFlow(this WebApplicationBuilder builder)
    {
        builder.Services.AddOptions<DataOptions>()
            .Bind(builder.Configuration)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        builder.Services.TryAddSingleton(TimeProvider.System);

        builder.Services.AddData();
        builder.Services.AddSettings();
        return builder;
    }

    public static WebApplication MapCretFlow(this WebApplication app)
    {
        app.MapHealthChecks("/readyz", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains(DataServiceCollectionExtensions.ReadinessTag),
            ResponseWriter = ReadinessResponse.WriteAsync,
        });
        app.MapSettingsEndpoints();
        return app;
    }

    public static async Task<int> RunCretFlowAsync(this WebApplication app)
    {
        try
        {
            await app.StartAsync();
        }
        catch (DatabaseStartException exception)
        {
            LogStartStopped(app.Logger, exception.Message);
            return 1;
        }

        await app.WaitForShutdownAsync();
        return 0;
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "CretFlow did not start: {Reason}")]
    private static partial void LogStartStopped(ILogger logger, string reason);
}

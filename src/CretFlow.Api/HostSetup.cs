using System.Net;
using CretFlow.Api.Access;
using CretFlow.Api.Attention;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Settings;
using CretFlow.Connectors.Google;
using CretFlow.Connectors.Microsoft365;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace CretFlow.Api;

internal static partial class HostSetup
{
    public const string OtlpEndpointVariable = "OTEL_EXPORTER_OTLP_ENDPOINT";
    public const string RequestLineLogCategory = "Microsoft.AspNetCore.Hosting.Diagnostics";

    public static WebApplicationBuilder AddCretFlow(this WebApplicationBuilder builder)
    {
        builder.Services.AddOptions<CretFlowOptions>()
            .Bind(builder.Configuration)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        builder.Services.AddOptions<DataOptions>()
            .Bind(builder.Configuration)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        builder.Services.TryAddSingleton(TimeProvider.System);

        // Logs go to standard output only. The host's defaults also write to the debugger and, on Windows, to the
        // event log, which throws when a stop logs after its disposal.
        builder.Logging.ClearProviders();
        builder.Logging.AddJsonConsole(console =>
        {
            console.UseUtcTimestamp = true;
            console.TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
        });
        // The host's request lines quote the query string, which on the OAuth redirect holds the code and the state
        // (REQ-054): RequestLineLogRules keeps them at Warning for every provider, after the configuration's rules.
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<LoggerFilterOptions>, RequestLineLogRules>());
        builder.AddTelemetry();
        builder.Services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IOptions<CretFlowOptions>>((forwarded, options) => TrustOnly(forwarded, options.Value.TrustedProxyEntries()));
        builder.Services.AddSingleton<UntrustedProxyWarning>();
        builder.Services.AddHealthChecks();

        builder.Services.AddData();
        builder.Services.AddAccess();
        builder.Services.AddProviderHttpClients();
        builder.Services.AddProviderConnections();
        builder.Services.AddAttention();
        builder.Services.AddMicrosoft365Connector();
        builder.Services.AddGoogleConnector();
        builder.Services.AddFlows();
        builder.Services.AddRuns();
        builder.Services.AddActivityHistory();
        builder.Services.AddSettings();
        return builder;
    }

    public static WebApplication MapCretFlow(this WebApplication app)
    {
        // Resolved per request: resolving it here would read the options before the start has validated them,
        // and an invalid setting would then end the start without its message.
        app.Use((context, next) =>
        {
            context.RequestServices.GetRequiredService<UntrustedProxyWarning>().Inspect(context);
            return next(context);
        });
        app.UseForwardedHeaders();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.UseAntiforgeryValidation();
        app.UseRequestBodyLimit();
        app.MapHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks("/readyz", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains(DataServiceCollectionExtensions.ReadinessTag),
            ResponseWriter = ReadinessResponse.WriteAsync,
        }).AllowAnonymous();
        app.MapSetupEndpoints();
        app.MapSessionEndpoints();
        app.MapConnectionEndpoints();
        app.MapAuthorizationEndpoints();
        app.MapConnectionCalendarEndpoints();
        app.MapAttentionEndpoints();
        app.MapActivityHistoryEndpoints();
        app.MapFlowEndpoints();
        app.MapSettingsEndpoints();
        app.MapWebRoot();
        return app;
    }

    public static async Task<int> RunCretFlowAsync(this WebApplication app)
    {
        try
        {
            await app.StartAsync();
        }
        catch (OptionsValidationException exception)
        {
            foreach (var failure in exception.Failures)
            {
                LogStartStopped(app.Logger, failure);
            }

            return 1;
        }
        catch (DatabaseStartException exception)
        {
            LogStartStopped(app.Logger, exception.Message);
            return 1;
        }

        await app.WaitForShutdownAsync();
        return 0;
    }

    // Telemetry leaves the machine only when the owner sets an OTLP endpoint.
    private static void AddTelemetry(this WebApplicationBuilder builder)
    {
        if (string.IsNullOrWhiteSpace(builder.Configuration[OtlpEndpointVariable]))
        {
            return;
        }

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("CretFlow"))
            .WithTracing(tracing => tracing
                .AddSource("CretFlow.*")
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation(GoogleSpanRedaction.Configure))
            .WithMetrics(metrics => metrics
                .AddMeter("CretFlow")
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation())
            .WithLogging()
            .UseOtlpExporter();

        // The setup code is for the console of this machine only; it never leaves with the exported logs.
        builder.Logging.AddFilter<OpenTelemetryLoggerProvider>(SetupCodeAnnouncement.LogCategory, LogLevel.None);
    }

    private static void TrustOnly(ForwardedHeadersOptions forwarded, IReadOnlyList<string> trustedProxies)
    {
        forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        forwarded.KnownProxies.Clear();
        forwarded.KnownIPNetworks.Clear();
        foreach (var entry in trustedProxies)
        {
            if (IPAddress.TryParse(entry, out var address))
            {
                forwarded.KnownProxies.Add(address);
            }
            else
            {
                forwarded.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(entry));
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "CretFlow did not start: {Reason}")]
    private static partial void LogStartStopped(ILogger logger, string reason);
}

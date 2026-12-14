namespace CretFlow.Api.Runs;

internal static class SchedulerServiceCollectionExtensions
{
    // The scheduler is registered after the instance lease's service (AddData), so the host stops it first: it waits
    // for its runs while the lease is still held.
    public static IServiceCollection AddScheduler(this IServiceCollection services)
    {
        services.AddSingleton<RunSlots>();
        services.AddScoped<ScheduleDueFlows>();
        services.AddScoped<ResumeFlowsForConnections>();
        services.AddScoped<RunFlowNow>();
        services.AddHostedService<FlowScheduler>();
        return services;
    }
}

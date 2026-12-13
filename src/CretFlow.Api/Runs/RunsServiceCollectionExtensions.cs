namespace CretFlow.Api.Runs;

internal static class RunsServiceCollectionExtensions
{
    public static IServiceCollection AddRuns(this IServiceCollection services)
    {
        services.AddScoped<ILinkRepository, LinkRepository>();
        services.AddScoped<IRetryItemRepository, RetryItemRepository>();
        services.AddScoped<IRunRepository, RunRepository>();
        services.AddSingleton<RunProgress>();
        services.AddSingleton<IRunHooks, NoRunHooks>();
        services.AddRunSteps();
        services.AddHeldRemovals();
        services.AddRetrySet();
        services.AddScoped<ExecuteRun>();
        services.AddScheduler();
        return services;
    }
}

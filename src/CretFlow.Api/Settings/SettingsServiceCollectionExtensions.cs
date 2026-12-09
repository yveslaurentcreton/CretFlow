namespace CretFlow.Api.Settings;

internal static class SettingsServiceCollectionExtensions
{
    public static IServiceCollection AddSettings(this IServiceCollection services)
    {
        services.AddScoped<BackUpNow>();
        services.AddScoped<GetPublicUrl>();
        services.AddSingleton<GetVersion>();
        return services;
    }
}

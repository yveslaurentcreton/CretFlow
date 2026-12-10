using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Google.Events;
using CretFlow.Connectors.Google.Flows;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Connectors.Google;

public static class GoogleServiceCollectionExtensions
{
    // The profile under its own type as well, for the setup facts of the wizard. The Calendar API's client is
    // registered by the host with its other provider clients, under GoogleCalendarApi.HttpClientName.
    public static IServiceCollection AddGoogleConnector(this IServiceCollection services)
    {
        services.AddSingleton<GoogleAuthorizationProfile>();
        services.AddSingleton<IAuthorizationProfile>(provider => provider.GetRequiredService<GoogleAuthorizationProfile>());
        services.AddScoped<INodeType, GoogleCalendarMirrorNodeType>();
        services.AddSingleton<GoogleWritePacer>();
        return services;
    }
}

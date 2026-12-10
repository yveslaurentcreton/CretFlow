using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Microsoft365.Graph;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Connectors.Microsoft365;

public static class Microsoft365ServiceCollectionExtensions
{
    // The profile under its own type as well, for the setup facts of the wizard.
    public static IServiceCollection AddMicrosoft365Connector(this IServiceCollection services)
    {
        services.AddSingleton<Microsoft365AuthorizationProfile>();
        services.AddSingleton<IAuthorizationProfile>(provider => provider.GetRequiredService<Microsoft365AuthorizationProfile>());
        services.AddSingleton<GraphMailboxGate>();
        return services;
    }
}

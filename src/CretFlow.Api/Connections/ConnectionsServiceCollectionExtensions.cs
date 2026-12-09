using FluentValidation;

namespace CretFlow.Api.Connections;

internal static class ConnectionsServiceCollectionExtensions
{
    public static IServiceCollection AddProviderConnections(this IServiceCollection services)
    {
        services.AddSingleton<ICredentialProtector, DataProtectionCredentialProtector>();
        services.AddSingleton<AuthorizationProfiles>();
        services.AddSingleton<IConnectionUsage, NoConnectionUsage>();
        services.AddScoped<IConnectionRepository, ConnectionRepository>();
        services.AddScoped<IPendingAuthorizationRepository, PendingAuthorizationRepository>();
        services.AddScoped<ListConnections>();
        services.AddScoped<GetConnection>();
        services.AddScoped<CreateConnection>();
        services.AddScoped<RenameConnection>();
        services.AddScoped<ReplaceConnectionSecret>();
        services.AddScoped<RemoveConnection>();
        services.AddScoped<CheckStoredCredentials>();
        services.AddSingleton<IValidator<CreateConnectionRequest>, CreateConnectionRequestValidator>();
        services.AddSingleton<IValidator<RenameConnectionRequest>, RenameConnectionRequestValidator>();
        services.AddSingleton<IValidator<ReplaceConnectionSecretRequest>, ReplaceConnectionSecretRequestValidator>();

        // After the database start and the instance lease (AddData), before the application takes requests.
        services.AddHostedService<StoredCredentialsCheck>();
        return services;
    }
}

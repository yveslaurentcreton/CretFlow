using CretFlow.Connectors.Authorization;
using FluentValidation;

namespace CretFlow.Api.Connections;

internal static class ConnectionsServiceCollectionExtensions
{
    public static IServiceCollection AddProviderConnections(this IServiceCollection services)
    {
        services.AddSingleton<ICredentialProtector, DataProtectionCredentialProtector>();
        services.AddSingleton<AuthorizationProfiles>();
        services.AddSingleton<ConnectionUseGate>();
        services.AddScoped<IConnectionRepository, ConnectionRepository>();
        services.AddScoped<IConnectionStates, ConnectionStates>();
        services.AddScoped<IPendingAuthorizationRepository, PendingAuthorizationRepository>();
        services.AddScoped<ListConnections>();
        services.AddScoped<GetConnection>();
        services.AddScoped<CreateConnection>();
        services.AddScoped<RenameConnection>();
        services.AddScoped<ReplaceConnectionSecret>();
        services.AddScoped<RemoveConnection>();
        services.AddScoped<CheckStoredCredentials>();
        services.AddScoped<CheckSecretExpiry>();
        services.AddScoped<StartAuthorization>();
        services.AddScoped<CompleteAuthorization>();
        services.AddScoped<GetAuthorization>();
        services.AddScoped<CompletePastedAuthorization>();
        services.AddScoped<RefreshAccessToken>();
        services.AddScoped<RemoveOldAuthorizations>();
        services.AddScoped<ConnectionAttention>();
        services.AddScoped<Attention.IAttentionSubjects, ConnectionAttentionSubjects>();
        services.AddScoped<GoogleCalendarCalls>();
        services.AddScoped<ListConnectionCalendars>();
        services.AddScoped<CreateConnectionCalendar>();
        services.AddScoped<ChooseTargetCalendar>();
        services.AddScoped<Connectors.Google.Flows.IGoogleCalendarAccessSource, GoogleCalendarAccessSource>();
        services.AddSingleton<ITokenEndpointClient, TokenEndpointClient>();
        services.AddSingleton<AccessTokenCache>();
        services.AddSingleton<IAccessTokenSource, ConnectionAccessTokenSource>();
        services.AddSingleton<IValidator<CreateConnectionRequest>, CreateConnectionRequestValidator>();
        services.AddSingleton<IValidator<RenameConnectionRequest>, RenameConnectionRequestValidator>();
        services.AddSingleton<IValidator<ReplaceConnectionSecretRequest>, ReplaceConnectionSecretRequestValidator>();
        services.AddSingleton<IValidator<StartAuthorizationRequest>, StartAuthorizationRequestValidator>();
        services.AddSingleton<IValidator<CompletePastedAuthorizationRequest>, CompletePastedAuthorizationRequestValidator>();
        services.AddSingleton<IValidator<CreateConnectionCalendarRequest>, CreateConnectionCalendarRequestValidator>();
        services.AddSingleton<IValidator<ChooseTargetCalendarRequest>, ChooseTargetCalendarRequestValidator>();

        // After the database start and the instance lease (AddData), before the application takes requests.
        services.AddHostedService<StoredCredentialsCheck>();
        services.AddHostedService<SecretExpiryCheck>();
        services.AddHostedService<OldAuthorizationsCleanup>();
        return services;
    }
}

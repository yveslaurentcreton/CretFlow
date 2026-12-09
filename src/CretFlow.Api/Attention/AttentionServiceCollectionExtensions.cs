namespace CretFlow.Api.Attention;

internal static class AttentionServiceCollectionExtensions
{
    public static IServiceCollection AddAttention(this IServiceCollection services)
    {
        services.AddScoped<IAttentionItemRepository, AttentionItemRepository>();
        services.AddScoped<AttentionItems>();
        services.AddScoped<ListAttentionItems>();
        services.AddScoped<RemoveResolvedAttentionItems>();
        services.AddHostedService<ResolvedAttentionCleanup>();
        return services;
    }
}

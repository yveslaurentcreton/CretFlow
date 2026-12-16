using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CretFlow.Api.Data;

internal static class DataServiceCollectionExtensions
{
    public const string ReadinessTag = "ready";

    public static IServiceCollection AddData(this IServiceCollection services)
    {
        services.AddDbContextFactory<CretFlowDbContext>((provider, database) =>
            database.UseCretFlowDatabase(provider.GetRequiredService<IOptions<DataOptions>>().Value.ConnectionString()));
        services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<CretFlowDbContext>());

        services.AddSingleton<DatabaseBackup>();
        services.AddSingleton<BackUpDaily>();
        services.AddSingleton<DatabaseMigrator>();
        services.AddSingleton<InstanceLeaseHolder>();
        services.AddSingleton<MigrateCommand>();

        // Registration order is start order: the schema first, then the lease, then the daily backup.
        services.AddHostedService<DatabaseStartup>();
        services.AddHostedService<InstanceLeaseService>();
        services.AddHostedService<DailyBackupService>();

        services.AddDataProtection().SetApplicationName("CretFlow");
        services.AddOptions<KeyManagementOptions>()
            .Configure<IOptions<DataOptions>, ILoggerFactory>((keyManagement, data, loggerFactory) =>
                keyManagement.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(data.Value.FullKeysDirectory()), loggerFactory));

        services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>(DatabaseHealthCheck.Name, tags: [ReadinessTag])
            .AddCheck<MigrationsHealthCheck>(MigrationsHealthCheck.Name, tags: [ReadinessTag])
            .AddCheck<InstanceLeaseHealthCheck>(InstanceLeaseHealthCheck.Name, tags: [ReadinessTag]);

        return services;
    }
}

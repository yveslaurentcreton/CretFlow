using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace CretFlow.Api.Data;

internal sealed class DatabaseHealthCheck(IDbContextFactory<CretFlowDbContext> contextFactory) : IHealthCheck
{
    public const string Name = "database";

    private readonly IDbContextFactory<CretFlowDbContext> _contextFactory = contextFactory;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
    {
        await using var database = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await database.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy();
    }
}

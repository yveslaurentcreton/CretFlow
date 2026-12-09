using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace CretFlow.Api.Data;

internal sealed class MigrationsHealthCheck(IDbContextFactory<CretFlowDbContext> contextFactory) : IHealthCheck
{
    public const string Name = "migrations";

    private readonly IDbContextFactory<CretFlowDbContext> _contextFactory = contextFactory;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
    {
        await using var database = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var pending = await database.Database.GetPendingMigrationsAsync(cancellationToken);
        return pending.Any() ? HealthCheckResult.Unhealthy() : HealthCheckResult.Healthy();
    }
}

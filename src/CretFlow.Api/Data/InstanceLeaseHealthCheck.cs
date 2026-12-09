using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace CretFlow.Api.Data;

internal sealed class InstanceLeaseHealthCheck(InstanceLeaseHolder lease) : IHealthCheck
{
    public const string Name = "instance lease";

    private readonly InstanceLeaseHolder _lease = lease;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken) =>
        Task.FromResult(_lease.IsHeld ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy());
}

using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace CretFlow.Api;

internal sealed record ReadinessResponse(string Status, IReadOnlyList<string> FailedChecks)
{
    // Only the status and the names of failed checks: readiness is anonymous and reveals nothing else.
    public static Task WriteAsync(HttpContext context, HealthReport report)
    {
        var failedChecks = report.Entries
            .Where(entry => entry.Value.Status != HealthStatus.Healthy)
            .Select(entry => entry.Key)
            .ToList();
        return context.Response.WriteAsJsonAsync(new ReadinessResponse(report.Status.ToString(), failedChecks));
    }
}

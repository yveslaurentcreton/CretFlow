using CretFlow.Api.Data;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CretFlow.Api.Connections;

// Only the instance that holds the instance lease works on connections (REQ-044, S-043): a second CretFlow process on
// the same data directory, perhaps with another key ring, must not set the running instance's connections aside or
// store values that the running instance cannot read. An instance without the lease first tries once to take or renew
// it, which never takes a live lease from another instance, so a late renewal, a jump of the clock or the lease of an
// instance that just stopped does not refuse a request. The filter runs after the session and anti-forgery checks.
internal sealed class InstanceLeaseGate(InstanceLeaseHolder lease) : IEndpointFilter
{
    public const string Reason = "instanceNotActive";

    private readonly InstanceLeaseHolder _lease = lease;

    public static async Task<bool> IsActiveAsync(InstanceLeaseHolder lease, CancellationToken cancellationToken)
    {
        if (lease.IsHeld)
        {
            return true;
        }

        await lease.TakeOrRenewAsync(cancellationToken);
        return lease.IsHeld;
    }

    public static ProblemHttpResult Refusal() => TypedResults.Problem(
        title: "This CretFlow instance is not active.",
        detail: "Another CretFlow process works on this data directory, or stopped less than two minutes ago without releasing it. This instance takes over when the other one stops.",
        statusCode: StatusCodes.Status503ServiceUnavailable,
        extensions: new Dictionary<string, object?> { ["reason"] = Reason });

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        await IsActiveAsync(_lease, context.HttpContext.RequestAborted) ? await next(context) : Refusal();
}

// Marks an endpoint that works only on the instance that holds the lease, and how it checks: the route group's filter,
// or the handler itself where the check must come after its own (the OAuth redirect checks the session first).
internal sealed class RequiresInstanceLease
{
    public static readonly RequiresInstanceLease ByFilter = new(checkedByHandler: false);
    public static readonly RequiresInstanceLease ByHandler = new(checkedByHandler: true);

    private RequiresInstanceLease(bool checkedByHandler) => CheckedByHandler = checkedByHandler;

    public bool CheckedByHandler { get; }
}

internal static class ConnectionRoutes
{
    public const string Prefix = "/api/connections";

    // Every endpoint under /api/connections is mapped on this group, so an endpoint added later has the gate.
    public static RouteGroupBuilder MapConnectionsGroup(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(Prefix);
        group.AddEndpointFilter<InstanceLeaseGate>().WithMetadata(RequiresInstanceLease.ByFilter);
        return group;
    }
}

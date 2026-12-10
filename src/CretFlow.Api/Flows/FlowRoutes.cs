using CretFlow.Api.Connections;
using Microsoft.AspNetCore.Http.Metadata;

namespace CretFlow.Api.Flows;

internal static class FlowRoutes
{
    public const string Prefix = "/api/flows";

    // A definition of the largest allowed shape is a few tens of kilobytes; a larger body is answered 413
    // (RequestBodyLimit).
    public const long MaximumRequestBodySize = 256 * 1024;

    // Every endpoint under /api/flows is mapped on this group, so an endpoint added later has the instance lease's gate
    // (REQ-044) and answers an illegal transition of the flow with 409.
    public static RouteGroupBuilder MapFlowsGroup(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(Prefix);
        group.AddEndpointFilter<InstanceLeaseGate>().WithMetadata(RequiresInstanceLease.ByFilter);
        group.AddEndpointFilter<FlowTransitionFilter>();
        group.WithMetadata(new RequestSizeLimit(MaximumRequestBodySize));
        return group;
    }
}

// A use case that asks the flow for a transition its state does not allow gets the domain exception; the owner gets
// 409 with the flow's state, and nothing is saved.
internal sealed class FlowTransitionFilter : IEndpointFilter
{
    public const string Reason = "illegalTransition";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (FlowTransitionException exception)
        {
            return TypedResults.Problem(
                title: "The flow's state does not allow this.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?>
                {
                    ["reason"] = Reason,
                    ["state"] = ConnectionApiValues.Of(exception.State),
                    ["transition"] = ConnectionApiValues.Of(exception.Transition),
                });
        }
    }
}

// Read by the endpoint routing middleware, which sets Kestrel's maximum body size for the endpoint, and by
// RequestBodyLimit, which enforces it on any server.
internal sealed record RequestSizeLimit(long? MaxRequestBodySize) : IRequestSizeLimitMetadata;

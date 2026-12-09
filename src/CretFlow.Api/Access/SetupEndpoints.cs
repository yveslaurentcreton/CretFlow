using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CretFlow.Api.Access;

// Anonymous only while no owner exists; afterwards both endpoints answer 404 to everyone.
internal static class SetupEndpoints
{
    public static IEndpointRouteBuilder MapSetupEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/setup", GetSetupAsync).AllowAnonymous();
        endpoints.MapPost("/api/setup", SetUpOwnerAsync).AllowAnonymous();
        return endpoints;
    }

    private static async Task<Results<NoContent, NotFound>> GetSetupAsync(
        HttpContext context,
        GetSetupStatus getSetupStatus,
        AntiforgeryTokens antiforgeryTokens,
        CancellationToken cancellationToken)
    {
        if (await getSetupStatus.ExecuteAsync(cancellationToken) == SetupStatus.Done)
        {
            return TypedResults.NotFound();
        }

        antiforgeryTokens.Issue(context);
        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, ValidationProblem, NotFound, Conflict>> SetUpOwnerAsync(
        SetUpOwnerRequest request,
        IValidator<SetUpOwnerRequest> validator,
        SetUpOwner setUpOwner,
        CancellationToken cancellationToken)
    {
        if (await validator.ValidationProblemAsync(request, cancellationToken) is { } invalid)
        {
            return invalid;
        }

        var outcome = await setUpOwner.ExecuteAsync(request, cancellationToken);
        return outcome switch
        {
            SetUpOwnerOutcome.Created => TypedResults.NoContent(),
            SetUpOwnerOutcome.Rejected rejected => TypedResults.ValidationProblem(rejected.Errors),
            SetUpOwnerOutcome.OwnerExists => TypedResults.NotFound(),
            SetUpOwnerOutcome.SetUpConcurrently => TypedResults.Conflict(),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }
}

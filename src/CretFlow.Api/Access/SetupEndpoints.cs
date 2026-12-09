using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CretFlow.Api.Access;

// Anonymous only while no owner exists; afterwards both endpoints answer 404 to everyone.
internal static partial class SetupEndpoints
{
    public const string SetupCodeField = "setupCode";

    public static IEndpointRouteBuilder MapSetupEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/setup", GetSetupAsync).AllowAnonymous();
        // Attempts share the sign-in rate limit, so the setup code cannot be guessed faster than a password.
        endpoints.MapPost("/api/setup", SetUpOwnerAsync).AllowAnonymous().RequireRateLimiting(SignInRateLimit.PolicyName);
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

    // The setup code is checked before anything else of the request, and a missing or wrong code gets one answer.
    private static async Task<Results<NoContent, ValidationProblem, NotFound, Conflict>> SetUpOwnerAsync(
        SetUpOwnerRequest request,
        GetSetupStatus getSetupStatus,
        SetupCode setupCode,
        IValidator<SetUpOwnerRequest> validator,
        SetUpOwner setUpOwner,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        if (await getSetupStatus.ExecuteAsync(cancellationToken) == SetupStatus.Done)
        {
            return TypedResults.NotFound();
        }

        if (!setupCode.Matches(request.SetupCode))
        {
            LogWrongSetupCode(loggerFactory.CreateLogger(typeof(SetupEndpoints).FullName!));
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { [SetupCodeField] = ["The setup code is not correct."] });
        }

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

    [LoggerMessage(Level = LogLevel.Warning, Message = "A setup request was refused because its setup code was missing or wrong")]
    private static partial void LogWrongSetupCode(ILogger logger);
}

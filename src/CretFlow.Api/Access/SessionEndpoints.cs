using System.Security.Claims;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CretFlow.Api.Access;

internal static class SessionEndpoints
{
    public static IEndpointRouteBuilder MapSessionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Asking for the session is anonymous, so a signed-out browser gets its anti-forgery token for the sign-in.
        endpoints.MapGet("/api/session", GetSession).AllowAnonymous();
        endpoints.MapPost("/api/session", SignInAsync).AllowAnonymous().RequireRateLimiting(SignInRateLimit.PolicyName);
        endpoints.MapDelete("/api/session", SignOutAsync);
        endpoints.MapPut("/api/session/password", ChangePasswordAsync).RequireRateLimiting(SignInRateLimit.PolicyName);
        return endpoints;
    }

    private static Results<Ok<GetSessionResponse>, UnauthorizedHttpResult> GetSession(
        ClaimsPrincipal user,
        HttpContext context,
        AntiforgeryTokens antiforgeryTokens)
    {
        antiforgeryTokens.Issue(context);
        if (user.Identity is not { IsAuthenticated: true, Name: { } userName })
        {
            return TypedResults.Unauthorized();
        }

        var displayName = user.FindFirstValue(OwnerClaimTypes.DisplayName) ?? userName;
        return TypedResults.Ok(new GetSessionResponse(UserName: userName, DisplayName: displayName));
    }

    private static async Task<Results<NoContent, ValidationProblem, UnauthorizedHttpResult, ProblemHttpResult>> SignInAsync(
        SignInRequest request,
        IValidator<SignInRequest> validator,
        SignIn signIn,
        CancellationToken cancellationToken)
    {
        if (await validator.ValidationProblemAsync(request, cancellationToken) is { } invalid)
        {
            return invalid;
        }

        var outcome = await signIn.ExecuteAsync(request, cancellationToken);
        return outcome switch
        {
            SignInOutcome.SignedIn => TypedResults.NoContent(),
            SignInOutcome.Rejected => TypedResults.Unauthorized(),
            SignInOutcome.LockedOut lockedOut => Locked(lockedOut.Until),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }

    private static async Task<NoContent> SignOutAsync(ClaimsPrincipal user, SignOut signOut, CancellationToken cancellationToken)
    {
        await signOut.ExecuteAsync(user, cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, ValidationProblem, UnauthorizedHttpResult, ProblemHttpResult>> ChangePasswordAsync(
        ChangePasswordRequest request,
        ClaimsPrincipal user,
        IValidator<ChangePasswordRequest> validator,
        ChangePassword changePassword,
        CancellationToken cancellationToken)
    {
        if (await validator.ValidationProblemAsync(request, cancellationToken) is { } invalid)
        {
            return invalid;
        }

        var ownerId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (ownerId is null)
        {
            return TypedResults.Unauthorized();
        }

        var outcome = await changePassword.ExecuteAsync(ownerId, request, cancellationToken);
        return outcome switch
        {
            ChangePasswordOutcome.Changed => TypedResults.NoContent(),
            ChangePasswordOutcome.WrongCurrentPassword => TypedResults.ValidationProblem(
                new Dictionary<string, string[]> { ["currentPassword"] = ["The current password is not correct."] }),
            ChangePasswordOutcome.LockedOut lockedOut => Locked(lockedOut.Until),
            ChangePasswordOutcome.Rejected rejected => TypedResults.ValidationProblem(rejected.Errors),
            ChangePasswordOutcome.OwnerGone => TypedResults.Unauthorized(),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }

    // The same answer for every attempt during the lockout, whatever it gave.
    private static ProblemHttpResult Locked(DateTimeOffset until) => TypedResults.Problem(
        title: "The account is locked after too many failed sign-ins.",
        statusCode: StatusCodes.Status423Locked,
        extensions: new Dictionary<string, object?> { ["lockedUntil"] = until });
}

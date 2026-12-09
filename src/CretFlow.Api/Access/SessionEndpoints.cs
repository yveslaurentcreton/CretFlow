using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CretFlow.Api.Access;

internal static class SessionEndpoints
{
    public static IEndpointRouteBuilder MapSessionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/session", GetSession);
        return endpoints;
    }

    private static Results<Ok<GetSessionResponse>, UnauthorizedHttpResult> GetSession(ClaimsPrincipal user)
    {
        if (user.Identity is not { IsAuthenticated: true, Name: { } userName })
        {
            return TypedResults.Unauthorized();
        }

        var displayName = user.FindFirstValue(OwnerClaimTypes.DisplayName) ?? userName;
        return TypedResults.Ok(new GetSessionResponse(UserName: userName, DisplayName: displayName));
    }
}

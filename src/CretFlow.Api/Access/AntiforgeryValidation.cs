using Microsoft.AspNetCore.Antiforgery;

namespace CretFlow.Api.Access;

internal static class AntiforgeryValidation
{
    private static readonly PathString ApiPath = new("/api");

    // Every state-changing API request carries the token, the sign-in and the setup included. The check runs after
    // authorization, so a request without a session is answered 401 before it is checked here.
    public static IApplicationBuilder UseAntiforgeryValidation(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments(ApiPath) || IsSafe(context.Request.Method))
            {
                await next(context);
                return;
            }

            var antiforgery = context.RequestServices.GetRequiredService<IAntiforgery>();
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                await TypedResults.Problem(title: "The anti-forgery token is missing or not valid.", statusCode: StatusCodes.Status400BadRequest)
                    .ExecuteAsync(context);
                return;
            }

            await next(context);
        });

    private static bool IsSafe(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method);
}

using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace CretFlow.Api.Access;

internal static class SignInRateLimit
{
    public const string PolicyName = "sign-in";
    public const int AttemptsPerWindow = 5;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    public static void AddSignInPolicy(this RateLimiterOptions rateLimiter)
    {
        rateLimiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        rateLimiter.OnRejected = (rejected, _) =>
        {
            if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            {
                rejected.HttpContext.Response.Headers.RetryAfter =
                    Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
            }

            return ValueTask.CompletedTask;
        };
        rateLimiter.AddPolicy(PolicyName, context => RateLimitPartition.Get(
            context.Connection.RemoteIpAddress?.ToString() ?? "",
            _ => new FixedWindowAttemptLimiter(AttemptsPerWindow, Window, context.RequestServices.GetRequiredService<TimeProvider>())));
    }
}

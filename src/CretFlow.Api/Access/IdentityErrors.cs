using Microsoft.AspNetCore.Identity;

namespace CretFlow.Api.Access;

internal static class IdentityErrors
{
    // Identity names its errors by code; the request fields are named as in JSON.
    public static IReadOnlyDictionary<string, string[]> ByField(IdentityResult result, string passwordField = "password") =>
        result.Errors
            .GroupBy(error => error.Code.StartsWith("Password", StringComparison.Ordinal) ? passwordField : "userName")
            .ToDictionary(group => group.Key, group => group.Select(error => error.Description).ToArray());
}

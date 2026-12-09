using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CretFlow.Api;

internal static class ValidationProblems
{
    // Null when the request is valid; otherwise the 400 answer, with errors under the JSON names of the fields.
    public static async Task<ValidationProblem?> ValidationProblemAsync<TRequest>(this IValidator<TRequest> validator, TRequest request, CancellationToken cancellationToken)
    {
        var result = await validator.ValidateAsync(request, cancellationToken);
        return result.IsValid ? null : TypedResults.ValidationProblem(ByJsonName(result));
    }

    private static Dictionary<string, string[]> ByJsonName(ValidationResult result) =>
        result.Errors
            .GroupBy(failure => JsonName(failure.PropertyName))
            .ToDictionary(group => group.Key, group => group.Select(failure => failure.ErrorMessage).ToArray());

    // A nested property, such as ProviderSettings.TenantId, becomes providerSettings.tenantId.
    private static string JsonName(string propertyName) =>
        string.Join('.', propertyName.Split('.').Select(JsonNamingPolicy.CamelCase.ConvertName));
}

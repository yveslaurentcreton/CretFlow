using System.Globalization;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CretFlow.Api.Runs;

// The activity history (REQ-049) and one appointment's history (REQ-080). Reads of stored history only: they start no
// work, so they are not behind the instance lease.
internal static class ActivityHistoryEndpoints
{
    public const string RunsPrefix = "/api/runs";

    public static IEndpointRouteBuilder MapActivityHistoryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // The answers hold titles and locations, and the search's address its text: no browser or proxy stores them.
        var history = endpoints.MapGroup("").AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
        history.MapGet(RunsPrefix, ListAsync);
        history.MapGet(RunsPrefix + "/{id:guid}", GetAsync);
        history.MapGet(RunsPrefix + "/search", SearchAsync);
        history.MapGet("/api/links/{linkId:guid}/history", LinkHistoryAsync);
        return endpoints;
    }

    // outcome: succeeded, failedItems, held, paused, throttled, failed (runs with failed items, and runs that failed as
    // a whole, each with its failed items) or interrupted. before: the Next of the previous page, or any UTC time.
    private static async Task<Results<Ok<ListRunsResponse>, ValidationProblem>> ListAsync(
        Guid? flowId,
        string? outcome,
        string? before,
        int? limit,
        ReadActivityHistory history,
        CancellationToken cancellationToken)
    {
        var problems = new Dictionary<string, string[]>();
        HistoryOutcome? parsedOutcome = null;
        if (outcome is not null)
        {
            parsedOutcome = Enum.GetValues<HistoryOutcome>().Cast<HistoryOutcome?>().FirstOrDefault(value => RunValues.Name(value!.Value) == outcome);
            if (parsedOutcome is null)
            {
                problems["outcome"] = ["The outcome is succeeded, failedItems, held, paused, throttled, failed or interrupted."];
            }
        }

        DateTime? parsedBefore = null;
        if (before is not null)
        {
            if (DateTimeOffset.TryParse(before, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time))
            {
                parsedBefore = time.UtcDateTime;
            }
            else
            {
                problems["before"] = ["Before is a time in ISO 8601, such as the next of the previous page."];
            }
        }

        if (limit is < 1 or > ReadActivityHistory.MaximumPageSize)
        {
            problems["limit"] = [$"The limit is from 1 to {ReadActivityHistory.MaximumPageSize}."];
        }

        if (problems.Count > 0)
        {
            return TypedResults.ValidationProblem(problems);
        }

        return TypedResults.Ok(await history.ListAsync(flowId, parsedOutcome, parsedBefore, limit ?? ReadActivityHistory.MaximumPageSize, cancellationToken));
    }

    private static async Task<Results<Ok<GetRunResponse>, NotFound>> GetAsync(Guid id, ReadActivityHistory history, CancellationToken cancellationToken) =>
        await history.GetAsync(id, cancellationToken) is { } run ? TypedResults.Ok(run) : TypedResults.NotFound();

    private static async Task<Results<Ok<SearchRunItemsResponse>, ValidationProblem>> SearchAsync(string? q, ReadActivityHistory history, CancellationToken cancellationToken)
    {
        var text = q?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > ReadActivityHistory.MaximumSearchLength)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["q"] = [$"The search text has 1 to {ReadActivityHistory.MaximumSearchLength} characters."] });
        }

        return TypedResults.Ok(await history.SearchAsync(text, cancellationToken));
    }

    private static async Task<Results<Ok<LinkHistoryResponse>, NotFound>> LinkHistoryAsync(Guid linkId, ReadActivityHistory history, CancellationToken cancellationToken) =>
        await history.LinkHistoryAsync(linkId, cancellationToken) is { } link ? TypedResults.Ok(link) : TypedResults.NotFound();
}

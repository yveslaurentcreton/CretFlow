using System.Globalization;
using System.Text.Json;
using CretFlow.Api.Connections;
using CretFlow.Api.Runs;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CretFlow.Api.Flows;

// Deleting a flow (S-050), on the flows group: DELETE /api/flows/{id} with { mirrors: "remove" | "keep" }, and for a
// flow in Deleting POST .../deletion/retry and .../deletion/keep.
internal static class FlowDeletionEndpoints
{
    public const string NotDeleting = "notDeleting";
    public const string Remove = "remove";
    public const string Keep = "keep";
    public const string MarkerNotRemoved = "markerNotRemoved";

    public static RouteGroupBuilder MapFlowDeletion(this RouteGroupBuilder flows)
    {
        flows.MapDelete("/{id:guid}", DeleteAsync);
        flows.MapPost("/{id:guid}/deletion/retry", RetryAsync);
        flows.MapPost("/{id:guid}/deletion/keep", KeepAsync);
        return flows;
    }

    public static IServiceCollection AddFlowDeletion(this IServiceCollection services)
    {
        services.AddScoped<FlowRunClaim>();
        services.AddScoped<FlowDeletion>();
        services.AddScoped<DeleteFlow>();
        services.AddScoped<DeletionRun>();
        return services;
    }

    // The body is read here rather than bound, so that a request without one (which no endpoint would match as JSON)
    // meets the instance lease's gate first and is then refused with the field it lacks. A body beyond the flows group's
    // limit that was sent without its length fails while it is read (RequestBodyLimit); read here, that is answered here,
    // as the binding would (S-056).
    private static async Task<Results<NoContent, Ok<FlowDeletedResponse>, Accepted<FlowRemovalResponse>, ValidationProblem, NotFound, ProblemHttpResult>> DeleteAsync(
        Guid id,
        HttpRequest http,
        DeleteFlow deleteFlow,
        CancellationToken cancellationToken)
    {
        DeleteFlowRequest? request = null;
        if (http.HasJsonContentType())
        {
            try
            {
                request = await http.ReadFromJsonAsync<DeleteFlowRequest>(cancellationToken);
            }
            catch (JsonException)
            {
            }
            catch (BadHttpRequestException tooLarge) when (tooLarge.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                return TypedResults.Problem(
                    title: string.Create(CultureInfo.InvariantCulture, $"The request body is larger than {FlowRoutes.MaximumRequestBodySize} bytes."),
                    statusCode: StatusCodes.Status413PayloadTooLarge);
            }
        }

        DeletionChoice? choice = request?.Mirrors switch
        {
            Remove => DeletionChoice.Remove,
            Keep => DeletionChoice.Keep,
            _ => null,
        };
        if (choice is not { } chosen)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["mirrors"] = [$"Choose {Remove} or {Keep} for the flow's mirrors."] });
        }

        return Answer(await deleteFlow.ExecuteAsync(id, chosen, cancellationToken));
    }

    private static async Task<Results<NoContent, Ok<FlowDeletedResponse>, Accepted<FlowRemovalResponse>, ValidationProblem, NotFound, ProblemHttpResult>> RetryAsync(Guid id, DeleteFlow deleteFlow, CancellationToken cancellationToken) =>
        Answer(await deleteFlow.RetryAsync(id, cancellationToken));

    private static async Task<Results<NoContent, Ok<FlowDeletedResponse>, Accepted<FlowRemovalResponse>, ValidationProblem, NotFound, ProblemHttpResult>> KeepAsync(Guid id, DeleteFlow deleteFlow, CancellationToken cancellationToken) =>
        Answer(await deleteFlow.KeepRemainingAsync(id, cancellationToken));

    private static Results<NoContent, Ok<FlowDeletedResponse>, Accepted<FlowRemovalResponse>, ValidationProblem, NotFound, ProblemHttpResult> Answer(FlowDeletionOutcome outcome) => outcome switch
    {
        // The stop marker that stays is said in the answer, so that the screen tells the owner at that moment.
        FlowDeletionOutcome.Deleted { MarkerLeft: true } => TypedResults.Ok(new FlowDeletedResponse(MarkerLeft: true)),
        FlowDeletionOutcome.Deleted => TypedResults.NoContent(),
        FlowDeletionOutcome.RemovalStarted started => TypedResults.Accepted((string?)null, new FlowRemovalResponse(started.Remaining)),
        FlowDeletionOutcome.NotFound => TypedResults.NotFound(),
        FlowDeletionOutcome.RunInProgress => TypedResults.Problem(
            title: "A run of this flow is in progress. Try again when it has ended.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["reason"] = RunNowEndpoint.RunInProgress }),
        FlowDeletionOutcome.NotDeleting notDeleting => TypedResults.Problem(
            title: "The flow is not being deleted.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["reason"] = NotDeleting, ["state"] = ConnectionApiValues.Of(notDeleting.State) }),
        FlowDeletionOutcome.Conflict => TypedResults.Problem(
            title: "The flow changed while this request ran. Reload it and try again.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["reason"] = "flowChanged" }),
        FlowDeletionOutcome.MarkerNotRemoved => TypedResults.Problem(
            title: "The flow's stop marker could not be removed from the Google calendar just now, so nothing was deleted. Try again in a minute.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["reason"] = MarkerNotRemoved }),
        _ => InstanceLeaseGate.Refusal(),
    };
}

internal sealed record DeleteFlowRequest(string? Mirrors);

// A flow deleted with its mirrors kept whose stop marker stays on the calendar (S-039).
internal sealed record FlowDeletedResponse(bool MarkerLeft);

// The mirrors the removal has still to remove.
internal sealed record FlowRemovalResponse(int Remaining);

using System.Text.Json;
using CretFlow.Api.Connections;
using CretFlow.Api.Runs;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CretFlow.Api.Flows;

internal static class FlowEndpoints
{
    public const string NodeTypesPath = "/api/node-types";

    public static IEndpointRouteBuilder MapFlowEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // The catalogue reads nothing stored, so it needs no instance lease.
        endpoints.MapGet(NodeTypesPath, ListNodeTypes);

        var flows = endpoints.MapFlowsGroup();
        flows.MapGet("/{id:guid}", GetAsync);
        flows.MapPut("/{id:guid}/definition", SaveDefinitionAsync);
        flows.MapGet("/{id:guid}/versions", ListVersionsAsync);
        flows.MapRunNow();
        flows.MapHeldRemovals();
        flows.MapRetrySet();
        flows.MapFlowDeletion();
        endpoints.MapFlowManagementEndpoints(flows);
        return endpoints;
    }

    private static Ok<ListNodeTypesResponse> ListNodeTypes(NodeTypeCatalogue catalogue) =>
        TypedResults.Ok(new ListNodeTypesResponse([.. catalogue.All.Select(type => new ListNodeTypesResponse.NodeType(
            type.Key,
            ConnectionApiValues.Of(type.Kind),
            type.ConnectionProvider,
            type.SettingsSchema,
            type.DefaultSettings))],
            new ListNodeTypesResponse.Settings(FlowSettings.Declaration.Schema, FlowSettings.Declaration.Defaults)));

    private static async Task<Results<Ok<GetFlowResponse>, NotFound>> GetAsync(Guid id, GetFlow getFlow, CancellationToken cancellationToken)
    {
        var flow = await getFlow.ExecuteAsync(id, cancellationToken);
        return flow is null ? TypedResults.NotFound() : TypedResults.Ok(flow.ToGetResponse());
    }

    private static async Task<Results<Ok<SaveFlowDefinitionResponse>, ValidationProblem, NotFound, ProblemHttpResult>> SaveDefinitionAsync(
        Guid id,
        SaveFlowDefinitionRequest request,
        IValidator<SaveFlowDefinitionRequest> validator,
        SaveFlowDefinition saveFlowDefinition,
        CancellationToken cancellationToken)
    {
        if (await validator.ValidationProblemAsync(request, cancellationToken) is { } invalid)
        {
            return invalid;
        }

        var outcome = await saveFlowDefinition.ExecuteAsync(id, request.ToDefinition(), request.Name, request.ExpectedVersion!.Value, cancellationToken);
        return outcome switch
        {
            SaveFlowDefinitionOutcome.Saved saved => TypedResults.Ok(new SaveFlowDefinitionResponse(saved.Version, saved.Name)),
            SaveFlowDefinitionOutcome.ConnectionsFixed or SaveFlowDefinitionOutcome.RunInProgress => FlowConnectionsAnswers.Refused(outcome),
            SaveFlowDefinitionOutcome.NotFound => TypedResults.NotFound(),
            SaveFlowDefinitionOutcome.Invalid refused => DefinitionProblems(refused.Problems),
            SaveFlowDefinitionOutcome.VersionChanged changed => TypedResults.Problem(
                title: "The flow was saved with another version meanwhile. Reload it and try again.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["reason"] = "versionChanged", ["version"] = changed.StoredVersion }),
            SaveFlowDefinitionOutcome.ReauthorizationRequired reauthorization => TypedResults.Problem(
                title: "The connection must be authorized again with more permissions before the flow can use these settings.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?>
                {
                    ["reason"] = "reauthorizationRequired",
                    ["connectionId"] = reauthorization.ConnectionId,
                    ["scopes"] = reauthorization.Scopes,
                }),
            SaveFlowDefinitionOutcome.SourceInUse inUse => FlowManagementRoutes.SourceInUse(inUse.FlowId, inUse.FlowName),
            SaveFlowDefinitionOutcome.Conflict => TypedResults.Problem(
                title: "The flow changed while this request ran. Reload it and try again.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["reason"] = "flowChanged" }),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }

    // A page of at most 100 earlier versions, 50 unless limit says otherwise, before the version "before" if given.
    private static async Task<Results<Ok<ListFlowVersionsResponse>, ValidationProblem, NotFound>> ListVersionsAsync(
        Guid id,
        long? before,
        int? limit,
        ListFlowVersions listFlowVersions,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (limit is < 1 or > FlowVersionHistory.MaximumPageSize)
        {
            errors["limit"] = [$"A page has 1 to {FlowVersionHistory.MaximumPageSize} versions."];
        }

        if (before is < 1)
        {
            errors["before"] = ["Versions start at 1."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var page = await listFlowVersions.ExecuteAsync(id, before, limit ?? FlowVersionHistory.DefaultPageSize, cancellationToken);
        return page is null
            ? TypedResults.NotFound()
            : TypedResults.Ok(new ListFlowVersionsResponse(
                [.. page.Versions.Select(version => new ListFlowVersionsResponse.Item(version.Version, version.SavedAt, Parse(version.DefinitionJson)))],
                page.Next));
    }

    // One error per issue under the field's path in the request, and the same issues with their codes as "problems".
    private static ValidationProblem DefinitionProblems(IReadOnlyList<FlowDefinitionProblem> problems) =>
        TypedResults.ValidationProblem(
            problems.GroupBy(problem => $"definition.{problem.Field}").ToDictionary(group => group.Key, group => group.Select(problem => problem.Message).ToArray()),
            title: "The flow definition is not valid.",
            extensions: new Dictionary<string, object?>
            {
                ["problems"] = problems.Select(problem => new { field = $"definition.{problem.Field}", code = problem.Code, message = problem.Message, nodeId = problem.NodeId }).ToList(),
            });

    private static GetFlowResponse ToGetResponse(this FlowDetails details)
    {
        var flow = details.Flow;
        var item = details.Item;
        return new GetFlowResponse
        {
            Id = flow.Id,
            Name = flow.Name,
            State = ConnectionApiValues.Of(flow.State),
            PauseReason = ConnectionApiValues.Of(flow.PauseReason),
            PausedAt = flow.PausedAt,
            Version = flow.DefinitionVersion,
            Definition = Parse(flow.DefinitionJson),
            DefinitionSavedAt = flow.DefinitionSavedAt,
            CreatedAt = flow.CreatedAt,
            LastRunAt = flow.LastRunAt,
            LastSuccessAt = flow.LastSuccessAt,
            NextDueAt = flow.NextDueAt,
            LastRebaselineAt = flow.LastRebaselineAt,
            NextRebaselineAt = flow.NextRebaselineAt,
            SourceConnectionId = item.SourceConnectionId,
            SourceConnectionLabel = item.SourceConnectionLabel,
            TargetConnectionId = item.TargetConnectionId,
            TargetConnectionLabel = item.TargetConnectionLabel,
            TargetCalendarName = item.TargetCalendarName,
            LastChangeAt = item.LastChangeAt,
            MirroredCount = item.MirroredCount,
            UnansweredCount = item.UnansweredCount,
            LinkCount = item.LinkCount,
            DeletionStuck = flow.IsDeletionStuck,
            Late = item.Late,
            Running = item.Progress is not null,
            Progress = item.Progress is { } progress ? new ListFlowsResponse.RunProgress(progress.Read, progress.Applied, progress.Total) : null,
            ConnectionsFixed = details.ConnectionsFixed,
        };
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

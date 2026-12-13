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
        return endpoints;
    }

    private static Ok<ListNodeTypesResponse> ListNodeTypes(NodeTypeCatalogue catalogue) =>
        TypedResults.Ok(new ListNodeTypesResponse([.. catalogue.All.Select(type => new ListNodeTypesResponse.NodeType(
            type.Key,
            ConnectionApiValues.Of(type.Kind),
            type.ConnectionProvider,
            type.SettingsSchema,
            type.DefaultSettings))]));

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

        var outcome = await saveFlowDefinition.ExecuteAsync(id, request.ToDefinition(), request.ExpectedVersion!.Value, cancellationToken);
        return outcome switch
        {
            SaveFlowDefinitionOutcome.Saved saved => TypedResults.Ok(new SaveFlowDefinitionResponse(saved.Version)),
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
            SaveFlowDefinitionOutcome.Conflict => TypedResults.Problem(
                title: "The flow changed while this request ran. Reload it and try again.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["reason"] = "flowChanged" }),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }

    private static async Task<Results<Ok<ListFlowVersionsResponse>, NotFound>> ListVersionsAsync(Guid id, ListFlowVersions listFlowVersions, CancellationToken cancellationToken)
    {
        var versions = await listFlowVersions.ExecuteAsync(id, cancellationToken);
        return versions is null
            ? TypedResults.NotFound()
            : TypedResults.Ok(new ListFlowVersionsResponse([.. versions.Select(version => new ListFlowVersionsResponse.Item(version.Version, version.SavedAt, Parse(version.DefinitionJson)))]));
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

    private static GetFlowResponse ToGetResponse(this Flow flow)
    {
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
        };
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

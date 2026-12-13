using System.Text.Json;
using CretFlow.Api.Connections;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace CretFlow.Api.Flows;

// The calls the flows screens need (S-027): the template, creating, listing, enabling and disabling flows on the flows
// group, and the template and the flow defaults on groups of their own with the same instance lease gate, since they
// read and write stored flow data.
internal static class FlowManagementRoutes
{
    public const string TemplatesPath = "/api/flow-templates";
    public const string DefaultsPath = "/api/settings/flow-defaults";

    public static IEndpointRouteBuilder MapFlowManagementEndpoints(this IEndpointRouteBuilder endpoints, RouteGroupBuilder flows)
    {
        flows.MapGet("", ListAsync);
        flows.MapPost("", CreateAsync);
        flows.MapPost("/{id:guid}/enable", EnableAsync);
        flows.MapPost("/{id:guid}/disable", DisableAsync);
        endpoints.MapGatedGroup(TemplatesPath).MapGet("", ListTemplatesAsync);
        var defaults = endpoints.MapGatedGroup(DefaultsPath);
        defaults.MapGet("", GetDefaultsAsync);
        defaults.MapPut("", ChangeDefaultsAsync);
        return endpoints;
    }

    public static IServiceCollection AddFlowManagement(this IServiceCollection services)
    {
        services.AddScoped<IConnectionUsage, FlowConnectionUsage>();
        services.AddScoped<IFlowDefaultsRepository, FlowDefaultsRepository>();
        services.AddScoped<FlowVersionHistory>();
        services.AddScoped<CalendarMirrorTemplate>();
        services.AddScoped<CreateFlow>();
        services.AddScoped<ListFlows>();
        services.AddScoped<EnableFlow>();
        services.AddScoped<DisableFlow>();
        services.AddScoped<GetFlowDefaults>();
        services.AddScoped<ChangeFlowDefaults>();
        services.AddSingleton<IValidator<CreateFlowRequest>, CreateFlowRequestValidator>();
        return services;
    }

    private static RouteGroupBuilder MapGatedGroup(this IEndpointRouteBuilder endpoints, string prefix)
    {
        var group = endpoints.MapGroup(prefix);
        group.AddEndpointFilter<InstanceLeaseGate>().WithMetadata(RequiresInstanceLease.ByFilter);
        group.WithMetadata(new RequestSizeLimit(FlowRoutes.MaximumRequestBodySize));
        return group;
    }

    private static async Task<Ok<ListFlowTemplatesResponse>> ListTemplatesAsync(GetFlowDefaults getFlowDefaults, CancellationToken cancellationToken)
    {
        var defaults = await getFlowDefaults.ExecuteAsync(cancellationToken);
        defaults.Remove(FlowDefaultsValues.TitleRetentionDaysName);
        return TypedResults.Ok(new ListFlowTemplatesResponse(
        [
            new ListFlowTemplatesResponse.Template(CalendarMirrorTemplate.Key, CalendarMirrorTemplate.Name, CalendarMirrorTemplate.NodeTypes, JsonSerializer.SerializeToElement(defaults)),
        ]));
    }

    private static async Task<Ok<ListFlowsResponse>> ListAsync(ListFlows listFlows, CancellationToken cancellationToken)
    {
        var flows = await listFlows.ExecuteAsync(cancellationToken);
        return TypedResults.Ok(new ListFlowsResponse([.. flows.Select(item => new ListFlowsResponse.Item
        {
            Id = item.Flow.Id,
            Name = item.Flow.Name,
            State = ConnectionApiValues.Of(item.Flow.State),
            PauseReason = ConnectionApiValues.Of(item.Flow.PauseReason),
            PausedAt = item.Flow.PausedAt,
            SourceConnectionId = item.SourceConnectionId,
            SourceConnectionLabel = item.SourceConnectionLabel,
            TargetConnectionId = item.TargetConnectionId,
            TargetConnectionLabel = item.TargetConnectionLabel,
            TargetCalendarName = item.TargetCalendarName,
            LastRunAt = item.Flow.LastRunAt,
            LastSuccessAt = item.Flow.LastSuccessAt,
            LastChangeAt = item.LastChangeAt,
            MirroredCount = item.MirroredCount,
            UnansweredCount = item.UnansweredCount,
            LinkCount = item.LinkCount,
            DeletionStuck = item.Flow.IsDeletionStuck,
            Late = item.Late,
            LastRebaselineAt = item.Flow.LastRebaselineAt,
            Running = item.Progress is not null,
            Progress = item.Progress is { } progress ? new ListFlowsResponse.RunProgress(progress.Read, progress.Applied, progress.Total) : null,
        })]));
    }

    private static async Task<Results<Created<CreateFlowResponse>, ValidationProblem, ProblemHttpResult>> CreateAsync(
        CreateFlowRequest request,
        IValidator<CreateFlowRequest> validator,
        CreateFlow createFlow,
        CancellationToken cancellationToken)
    {
        if (await validator.ValidationProblemAsync(request, cancellationToken) is { } invalid)
        {
            return invalid;
        }

        var command = new CreateFlowCommand(request.Name!.Trim(), request.SourceConnectionId!.Value, request.TargetConnectionId!.Value, request.Settings);
        return await createFlow.ExecuteAsync(command, cancellationToken) switch
        {
            CreateFlowOutcome.Created created => TypedResults.Created(
                $"{FlowRoutes.Prefix}/{created.Flow.Id}",
                new CreateFlowResponse(created.Flow.Id, created.Flow.Name, ConnectionApiValues.Of(created.Flow.State), created.Flow.DefinitionVersion)),
            CreateFlowOutcome.Invalid refused => TypedResults.ValidationProblem(refused.Errors),
            CreateFlowOutcome.ConnectionNeedsReauthorization setAside => TypedResults.Problem(
                title: "The connection must be re-authorized before a flow can use it.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["reason"] = "connectionNeedsReauthorization", ["connectionId"] = setAside.ConnectionId }),
            CreateFlowOutcome.NoTargetCalendar missing => TypedResults.Problem(
                title: "The Google connection has no target calendar. Choose one on the connection first.",
                statusCode: StatusCodes.Status400BadRequest,
                extensions: new Dictionary<string, object?> { ["reason"] = "noTargetCalendar", ["connectionId"] = missing.ConnectionId }),
            CreateFlowOutcome.SourceInUse inUse => SourceInUse(inUse.FlowId, inUse.FlowName),
            CreateFlowOutcome.SettingsInvalid settings => Problems(settings.Problems.Select(problem => (problem.Field, problem.Code, problem.Message)), "The flow's settings are not valid."),
            CreateFlowOutcome.ReauthorizationRequired reauthorization => ReauthorizationRequired(reauthorization.ConnectionId, reauthorization.Scopes),
            _ => throw new System.Diagnostics.UnreachableException(),
        };
    }

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> EnableAsync(Guid id, EnableFlow enableFlow, CancellationToken cancellationToken) =>
        StateAnswer(await enableFlow.ExecuteAsync(id, cancellationToken));

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> DisableAsync(Guid id, DisableFlow disableFlow, CancellationToken cancellationToken) =>
        StateAnswer(await disableFlow.ExecuteAsync(id, cancellationToken));

    private static Results<NoContent, NotFound, ProblemHttpResult> StateAnswer(FlowStateOutcome outcome) => outcome switch
    {
        FlowStateOutcome.Changed => TypedResults.NoContent(),
        FlowStateOutcome.NotFound => TypedResults.NotFound(),
        FlowStateOutcome.ReauthorizationRequired reauthorization => ReauthorizationRequired(reauthorization.ConnectionId, reauthorization.Scopes),
        FlowStateOutcome.DefinitionInvalid invalid => TypedResults.Problem(
            title: "The flow's definition is no longer valid. Change it before enabling the flow.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?>
            {
                ["reason"] = "definitionInvalid",
                ["problems"] = invalid.Problems.Select(problem => new { field = $"definition.{problem.Field}", code = problem.Code, message = problem.Message, nodeId = problem.NodeId }).ToList(),
            }),
        FlowStateOutcome.Conflict => TypedResults.Problem(
            title: "The flow changed while this request ran. Reload it and try again.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["reason"] = "flowChanged" }),
        _ => throw new System.Diagnostics.UnreachableException(),
    };

    private static async Task<Ok<JsonElement>> GetDefaultsAsync(GetFlowDefaults getFlowDefaults, CancellationToken cancellationToken) =>
        TypedResults.Ok(JsonSerializer.SerializeToElement(await getFlowDefaults.ExecuteAsync(cancellationToken)));

    private static async Task<Results<Ok<JsonElement>, ValidationProblem>> ChangeDefaultsAsync([FromBody] JsonElement body, ChangeFlowDefaults changeFlowDefaults, CancellationToken cancellationToken) =>
        await changeFlowDefaults.ExecuteAsync(body, cancellationToken) switch
        {
            ChangeFlowDefaultsOutcome.Changed changed => TypedResults.Ok(JsonSerializer.SerializeToElement(changed.Defaults)),
            ChangeFlowDefaultsOutcome.Invalid invalid => Problems(invalid.Problems.Select(problem => (problem.Field, problem.Code, problem.Message)), "The flow defaults are not valid."),
            _ => throw new System.Diagnostics.UnreachableException(),
        };

    // One source connection feeds one flow (REQ-015), on creation and on a saved definition alike.
    internal static ProblemHttpResult SourceInUse(Guid flowId, string flowName) => TypedResults.Problem(
        title: $"The flow {flowName} already mirrors this Microsoft 365 connection.",
        statusCode: StatusCodes.Status409Conflict,
        extensions: new Dictionary<string, object?> { ["reason"] = "sourceInUse", ["flowId"] = flowId, ["flowName"] = flowName });

    private static ProblemHttpResult ReauthorizationRequired(Guid connectionId, IReadOnlyList<string> scopes) => TypedResults.Problem(
        title: "The connection must be authorized again with more permissions before the flow can use these settings.",
        statusCode: StatusCodes.Status409Conflict,
        extensions: new Dictionary<string, object?>
        {
            ["reason"] = "reauthorizationRequired",
            ["connectionId"] = connectionId,
            ["scopes"] = scopes,
        });

    // One error per issue under its field, and the same issues with their codes as "problems", as a saved definition's.
    private static ValidationProblem Problems(IEnumerable<(string Field, string Code, string Message)> problems, string title)
    {
        var list = problems.ToList();
        return TypedResults.ValidationProblem(
            list.GroupBy(problem => problem.Field).ToDictionary(group => group.Key, group => group.Select(problem => problem.Message).ToArray()),
            title: title,
            extensions: new Dictionary<string, object?>
            {
                ["problems"] = list.Select(problem => new { field = problem.Field, code = problem.Code, message = problem.Message }).ToList(),
            });
    }
}

// Settings are optional overrides of the template's defaults, an object like GET /api/flow-templates gives them.
internal sealed record CreateFlowRequest(string? Template, string? Name, Guid? SourceConnectionId, Guid? TargetConnectionId, JsonElement? Settings);

internal sealed class CreateFlowRequestValidator : AbstractValidator<CreateFlowRequest>
{
    public CreateFlowRequestValidator()
    {
        RuleFor(request => request.Template)
            .Equal(CalendarMirrorTemplate.Key)
            .WithMessage($"Choose the template {CalendarMirrorTemplate.Key}.");
        RuleFor(request => request.Name)
            .Must(name => name?.Trim() is { Length: > 0 and <= Flow.NameMaximumLength })
            .WithMessage($"A flow's name has 1 to {Flow.NameMaximumLength} characters.");
        RuleFor(request => request.SourceConnectionId).NotNull().WithMessage("Choose the Microsoft 365 connection to mirror.");
        RuleFor(request => request.TargetConnectionId).NotNull().WithMessage("Choose the Google connection to mirror to.");
    }
}

internal sealed record CreateFlowResponse(Guid Id, string Name, string State, long Version);

internal sealed record ListFlowTemplatesResponse(IReadOnlyList<ListFlowTemplatesResponse.Template> Templates)
{
    // Defaults are the template's settings as a new flow starts from them now.
    public sealed record Template(string Key, string Name, IReadOnlyList<string> NodeTypes, JsonElement Defaults);
}

internal sealed record ListFlowsResponse(IReadOnlyList<ListFlowsResponse.Item> Flows)
{
    internal sealed record Item
    {
        public required Guid Id { get; init; }

        public required string Name { get; init; }

        public required string State { get; init; }

        public required string? PauseReason { get; init; }

        public required DateTime? PausedAt { get; init; }

        public required Guid? SourceConnectionId { get; init; }

        public required string? SourceConnectionLabel { get; init; }

        public required Guid? TargetConnectionId { get; init; }

        public required string? TargetConnectionLabel { get; init; }

        // The calendar the flow writes to, as it was copied when the flow was created.
        public required string? TargetCalendarName { get; init; }

        public required DateTime? LastRunAt { get; init; }

        public required DateTime? LastSuccessAt { get; init; }

        // When the last change was applied: a mirror created, updated, recreated, removed or retired.
        public required DateTime? LastChangeAt { get; init; }

        // Active mirrors whose event lies in the flow's window, and the unanswered invitations among them.
        public required int MirroredCount { get; init; }

        public required int UnansweredCount { get; init; }

        // Every mirror of the flow, active or retired: the events a deletion with "remove" removes, and while the flow
        // is being deleted, those that remain (S-050).
        public required int LinkCount { get; init; }

        // Deleting, and the removal of the mirrors stopped until the owner retries or keeps the rest.
        public required bool DeletionStuck { get; init; }

        // Enabled, and the last successful run is older than three intervals.
        public required bool Late { get; init; }

        public required DateTime? LastRebaselineAt { get; init; }

        public required bool Running { get; init; }

        public required RunProgress? Progress { get; init; }
    }

    // Items read so far, and items done of the total the run applies.
    internal sealed record RunProgress(int Read, int Applied, int Total);
}

using System.Text.Json;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Flows;

// Creates a disabled flow from the calendar mirror template (REQ-015): the settings start from the flow defaults with
// the owner's overrides, the action's calendar is the target connection's target calendar, and the definition is
// checked as every saved definition is. One source connection feeds one flow, because the trigger reads only its
// default calendar (REQ-019); creations run one at a time, so two of them cannot both take the same source.
internal sealed partial class CreateFlow(
    IConnectionRepository connections,
    IFlowRepository flows,
    IFlowDefaultsRepository defaults,
    CretFlowDbContext database,
    CalendarMirrorTemplate template,
    NodeTypeCatalogue catalogue,
    FlowDefinitionValidator validator,
    FlowCreationGate gate,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    ILogger<CreateFlow> logger)
{
    public const string SettingsField = "settings";

    private readonly IConnectionRepository _connections = connections;
    private readonly IFlowRepository _flows = flows;
    private readonly IFlowDefaultsRepository _defaults = defaults;
    private readonly CretFlowDbContext _database = database;
    private readonly CalendarMirrorTemplate _template = template;
    private readonly NodeTypeCatalogue _catalogue = catalogue;
    private readonly FlowDefinitionValidator _validator = validator;
    private readonly FlowCreationGate _gate = gate;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger<CreateFlow> _logger = logger;

    public async Task<CreateFlowOutcome> ExecuteAsync(CreateFlowCommand command, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await CreateAsync(command, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<CreateFlowOutcome> CreateAsync(CreateFlowCommand command, CancellationToken cancellationToken)
    {
        var source = await _connections.FindAsync(command.SourceConnectionId, cancellationToken);
        var target = await _connections.FindAsync(command.TargetConnectionId, cancellationToken);
        var errors = new Dictionary<string, string[]>();
        if (source is not { Provider: ProviderKeys.Microsoft365 })
        {
            errors["sourceConnectionId"] = ["Choose an existing Microsoft 365 connection as the source."];
        }

        if (target is not { Provider: ProviderKeys.Google })
        {
            errors["targetConnectionId"] = ["Choose an existing Google connection as the target."];
        }

        if (errors.Count > 0)
        {
            return new CreateFlowOutcome.Invalid(errors);
        }

        if (new[] { source!, target! }.FirstOrDefault(connection => connection.State is ConnectionState.ReauthorizationRequired) is { } setAside)
        {
            return new CreateFlowOutcome.ConnectionNeedsReauthorization(setAside.Id);
        }

        if (target!.TargetCalendarId is not { } calendarId || target.TargetCalendarName is not { } calendarName)
        {
            return new CreateFlowOutcome.NoTargetCalendar(target.Id);
        }

        if (await FindFlowReadingAsync(source!.Id, cancellationToken) is { } user)
        {
            return new CreateFlowOutcome.SourceInUse(user.Id, user.Name);
        }

        var templateDefaults = CalendarMirrorTemplate.Settings(await _defaults.GetAsync(cancellationToken));
        var settings = command.Settings is { ValueKind: not JsonValueKind.Null } overrides
            ? CalendarMirrorTemplate.WithOverrides(templateDefaults, overrides)
            : templateDefaults;
        if (settings is null)
        {
            return new CreateFlowOutcome.SettingsInvalid([new(SettingsField, NodeSettingsProblemCodes.NotAnObject, "The settings are an object of the template's settings, each name once.", NodeId: null)]);
        }

        var problems = _template.Check(settings, calendarId, calendarName);
        if (problems.Count > 0)
        {
            return new CreateFlowOutcome.SettingsInvalid([.. problems.Select(problem => new FlowDefinitionProblem($"{SettingsField}.{problem.Field}", problem.Code, problem.Message, NodeId: null))]);
        }

        var definition = _template.Build(source.Id, target.Id, calendarId, calendarName, settings);
        switch (await _validator.ValidateAsync(definition, cancellationToken))
        {
            case FlowDefinitionValidation.Invalid invalid:
                return new CreateFlowOutcome.SettingsInvalid([.. invalid.Problems.Select(problem => problem with { Field = $"definition.{problem.Field}" })]);
            case FlowDefinitionValidation.ReauthorizationRequired reauthorization:
                return new CreateFlowOutcome.ReauthorizationRequired(reauthorization.ConnectionId, reauthorization.Scopes);
        }

        var flow = Flow.Create(Guid.NewGuid(), command.Name, definition, _timeProvider.GetUtcNow().UtcDateTime);
        _flows.Add(flow);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogCreated(_logger, flow.Id);
        return new CreateFlowOutcome.Created(flow);
    }

    // The flow whose trigger reads the connection, if any, in any state.
    private async Task<ConnectionUser?> FindFlowReadingAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var stored = await _database.Flows.AsNoTracking()
            .Select(flow => new { flow.Id, flow.Name, flow.DefinitionJson })
            .ToListAsync(cancellationToken);
        return stored
            .Where(flow => FlowDefinition.FromJson(flow.DefinitionJson).Nodes.Any(node =>
                node.ConnectionId == connectionId && _catalogue.Find(node.Type)?.Kind is NodeKind.Trigger))
            .OrderBy(flow => flow.Name, StringComparer.OrdinalIgnoreCase)
            .Select(flow => new ConnectionUser(flow.Id, flow.Name))
            .FirstOrDefault();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Flow {FlowId} created from the calendar mirror template")]
    private static partial void LogCreated(ILogger logger, Guid flowId);
}

// A request that passed CreateFlowRequestValidator. Settings are the owner's overrides of the defaults, if any.
internal sealed record CreateFlowCommand(string Name, Guid SourceConnectionId, Guid TargetConnectionId, JsonElement? Settings);

internal abstract record CreateFlowOutcome
{
    private CreateFlowOutcome()
    {
    }

    public sealed record Created(Flow Flow) : CreateFlowOutcome;

    // A connection that does not exist or has the other provider, by request field.
    public sealed record Invalid(Dictionary<string, string[]> Errors) : CreateFlowOutcome;

    public sealed record ConnectionNeedsReauthorization(Guid ConnectionId) : CreateFlowOutcome;

    public sealed record NoTargetCalendar(Guid ConnectionId) : CreateFlowOutcome;

    public sealed record SourceInUse(Guid FlowId, string FlowName) : CreateFlowOutcome;

    // Problems of the settings, their fields the paths in the request ("settings.daysAhead").
    public sealed record SettingsInvalid(IReadOnlyList<FlowDefinitionProblem> Problems) : CreateFlowOutcome;

    public sealed record ReauthorizationRequired(Guid ConnectionId, IReadOnlyList<string> Scopes) : CreateFlowOutcome;
}

// One creation at a time on this instance, the only one that works on flows (REQ-044).
internal sealed class FlowCreationGate : IDisposable
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    public Task WaitAsync(CancellationToken cancellationToken) => _semaphore.WaitAsync(cancellationToken);

    public void Release() => _semaphore.Release();

    public void Dispose() => _semaphore.Dispose();
}

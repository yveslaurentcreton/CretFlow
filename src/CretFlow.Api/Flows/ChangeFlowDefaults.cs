using System.Text.Json;
using System.Text.Json.Nodes;
using CretFlow.Api.Data;
using CretFlow.Connectors.Flows;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Flows;

internal interface IFlowDefaultsRepository
{
    // The one row, tracked.
    Task<FlowDefaults> GetAsync(CancellationToken cancellationToken);
}

internal sealed class FlowDefaultsRepository(CretFlowDbContext database) : IFlowDefaultsRepository
{
    private readonly CretFlowDbContext _database = database;

    public Task<FlowDefaults> GetAsync(CancellationToken cancellationToken) =>
        _database.FlowDefaults.SingleAsync(defaults => defaults.Id == FlowDefaults.SingletonId, cancellationToken);
}

// The flow defaults as the API shows them: the template's settings with the title retention beside them.
internal static class FlowDefaultsValues
{
    public const string TitleRetentionDaysName = "titleRetentionDays";

    public static JsonObject Of(FlowDefaults defaults)
    {
        var values = CalendarMirrorTemplate.Settings(defaults);
        values[TitleRetentionDaysName] = defaults.TitleRetentionDays;
        return values;
    }
}

internal sealed class GetFlowDefaults(IFlowDefaultsRepository defaults)
{
    private readonly IFlowDefaultsRepository _defaults = defaults;

    public async Task<JsonObject> ExecuteAsync(CancellationToken cancellationToken) => FlowDefaultsValues.Of(await _defaults.GetAsync(cancellationToken));
}

// Replaces every flow default at once (REQ-015) and the title retention (REQ-059). Each setting has the range of its
// node type, so a default is always a value a flow can save; no existing flow changes. The row has no concurrency
// token: the last of two changes wins, as the owner's last save does.
internal sealed partial class ChangeFlowDefaults(
    IFlowDefaultsRepository defaults,
    CalendarMirrorTemplate template,
    IUnitOfWork unitOfWork,
    ILogger<ChangeFlowDefaults> logger)
{
    private readonly IFlowDefaultsRepository _defaults = defaults;
    private readonly CalendarMirrorTemplate _template = template;
    private readonly IUnitOfWork _unitOfWork = unitOfWork;
    private readonly ILogger<ChangeFlowDefaults> _logger = logger;

    public async Task<ChangeFlowDefaultsOutcome> ExecuteAsync(JsonElement body, CancellationToken cancellationToken)
    {
        if (body.ValueKind is not JsonValueKind.Object)
        {
            return new ChangeFlowDefaultsOutcome.Invalid([new("", NodeSettingsProblemCodes.NotAnObject, "The flow defaults are an object of every default and the title retention.")]);
        }

        if (CalendarMirrorTemplate.HasRepeatedName(body))
        {
            return new ChangeFlowDefaultsOutcome.Invalid([new("", NodeSettingsProblemCodes.Duplicate, "The flow defaults name each setting once.")]);
        }

        var settings = JsonNode.Parse(body.GetRawText())!.AsObject();
        var retention = settings[FlowDefaultsValues.TitleRetentionDaysName];
        settings.Remove(FlowDefaultsValues.TitleRetentionDaysName);
        var problems = new List<NodeSettingsProblem>(_template.CheckDefaults(settings));
        var titleRetentionDays = ReadRetention(retention, problems);
        if (problems.Count > 0)
        {
            return new ChangeFlowDefaultsOutcome.Invalid(problems);
        }

        var stored = await _defaults.GetAsync(cancellationToken);
        stored.Change(_template.ReadDefaults(settings, titleRetentionDays));
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogChanged(_logger, stored.TitleRetentionDays);
        return new ChangeFlowDefaultsOutcome.Changed(FlowDefaultsValues.Of(stored));
    }

    // A whole number of days from 0 to 365, read by the same rule as the node types' integer settings.
    private static int ReadRetention(JsonNode? retention, List<NodeSettingsProblem> problems)
    {
        var range = $"from {FlowDefaults.TitleRetentionMinimumDays} to {FlowDefaults.TitleRetentionMaximumDays}";
        if (retention is null)
        {
            problems.Add(new(FlowDefaultsValues.TitleRetentionDaysName, NodeSettingsProblemCodes.Required, $"The title retention is required: a number of days {range}."));
            return 0;
        }

        var element = JsonSerializer.SerializeToElement(retention);
        if (element.ValueKind is not JsonValueKind.Number || !element.TryGetInt32(out var days))
        {
            problems.Add(new(FlowDefaultsValues.TitleRetentionDaysName, NodeSettingsProblemCodes.WrongType, $"The title retention is a whole number of days {range}."));
            return 0;
        }

        if (days is < FlowDefaults.TitleRetentionMinimumDays or > FlowDefaults.TitleRetentionMaximumDays)
        {
            problems.Add(new(FlowDefaultsValues.TitleRetentionDaysName, NodeSettingsProblemCodes.OutOfRange, $"The title retention is {range} days."));
        }

        return days;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The flow defaults changed; titles are kept for {TitleRetentionDays} days")]
    private static partial void LogChanged(ILogger logger, int titleRetentionDays);
}

internal abstract record ChangeFlowDefaultsOutcome
{
    private ChangeFlowDefaultsOutcome()
    {
    }

    public sealed record Changed(JsonObject Defaults) : ChangeFlowDefaultsOutcome;

    // One problem per issue, its field the setting's name ("daysAhead", "marks.unanswered", "titleRetentionDays").
    public sealed record Invalid(IReadOnlyList<NodeSettingsProblem> Problems) : ChangeFlowDefaultsOutcome;
}

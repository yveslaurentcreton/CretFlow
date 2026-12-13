using System.Text.Json;
using System.Text.Json.Nodes;
using CretFlow.Api.Flows.Shape;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Google.Flows;
using CretFlow.Connectors.Microsoft365.Flows;

namespace CretFlow.Api.Flows;

// The one flow template (REQ-015): a Microsoft 365 calendar mirrored to a Google calendar by the trigger, the shape and
// the action, joined in that order. Its settings are one object: every setting with a default of the three nodes, by
// the name its node declares, and the flow's guard. The action's calendar is not among them: it is copied from the
// target connection when the flow is created. The flow defaults are the same object with the title retention beside it.
internal sealed class CalendarMirrorTemplate(NodeTypeCatalogue catalogue)
{
    public const string Key = "calendarMirror";
    public const string Name = "Mirror a Microsoft 365 calendar to Google";
    public const string SourceNodeId = "source";
    public const string ShapeNodeId = "shape";
    public const string TargetNodeId = "target";

    public static readonly IReadOnlyList<string> NodeTypes =
        [Microsoft365CalendarChangesNodeType.TypeKey, CalendarShapeNodeType.TypeKey, GoogleCalendarMirrorNodeType.TypeKey];

    // Where the nodes stand on the canvas of M-004, from left to right.
    private const double NodeSpacing = 240;

    // A calendar only to check the action's other settings, where no connection gives one (the flow defaults).
    private const string CheckedCalendar = "calendar";

    private readonly NodeTypeCatalogue _catalogue = catalogue;

    // The template's settings as the stored defaults give them.
    public static JsonObject Settings(FlowDefaults defaults) => new()
    {
        [Microsoft365CalendarChangesSettings.DaysBackName] = defaults.DaysBack,
        [Microsoft365CalendarChangesSettings.DaysAheadName] = defaults.DaysAhead,
        [Microsoft365CalendarChangesSettings.IntervalMinutesName] = defaults.IntervalMinutes,
        [CalendarShapeSettings.DetailLevelName] = defaults.DetailLevel switch
        {
            DetailLevel.BusyOnly => CalendarShapeSettings.BusyOnly,
            DetailLevel.Full => CalendarShapeSettings.Full,
            _ => CalendarShapeSettings.TitleTimeLocation,
        },
        [CalendarShapeSettings.MarksName] = new JsonObject
        {
            [CalendarShapeSettings.UnansweredName] = defaults.UnansweredMark,
            [CalendarShapeSettings.TentativeName] = defaults.TentativeMark,
            [CalendarShapeSettings.DeclinedName] = defaults.DeclinedMark,
        },
        [CalendarShapeSettings.MirrorDeclinedName] = defaults.MirrorDeclined,
        [CalendarShapeSettings.PrivateAppointmentsName] = defaults.PrivateAppointments is PrivateAppointments.Skip ? CalendarShapeSettings.Skip : CalendarShapeSettings.Mask,
        [GoogleCalendarMirrorSettings.RemindersName] = defaults.Reminders is ReminderMode.CalendarDefault
            ? GoogleCalendarMirrorSettings.RemindersCalendarDefault
            : GoogleCalendarMirrorSettings.RemindersNone,
        [GoogleCalendarMirrorSettings.MarkerEnabledName] = defaults.MarkerEnabled,
        [GoogleCalendarMirrorSettings.MarkerDelayMinutesName] = defaults.MarkerDelayMinutes,
        [FlowSettings.GuardName] = new JsonObject
        {
            [FlowSettings.MinimumName] = defaults.GuardMinimum,
            [FlowSettings.PercentName] = defaults.GuardPercent,
        },
    };

    // The defaults with the owner's overrides: a setting given replaces the default, and a group given in part (the
    // marks, the guard) replaces only the members it gives. Null when the overrides are not an object, or repeat a name.
    public static JsonObject? WithOverrides(JsonObject defaults, JsonElement overrides)
    {
        if (overrides.ValueKind is not JsonValueKind.Object || HasRepeatedName(overrides))
        {
            return null;
        }

        var merged = (JsonObject)defaults.DeepClone();
        Merge(merged, overrides);
        return merged;
    }

    // A JSON object can repeat a name, which no settings object may (NodeSettingsProblemCodes.Duplicate) and which a
    // JsonObject cannot hold.
    public static bool HasRepeatedName(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().GroupBy(property => property.Name, StringComparer.Ordinal).Any(group => group.Count() > 1)
            || element.EnumerateObject().Any(property => HasRepeatedName(property.Value)),
        JsonValueKind.Array => element.EnumerateArray().Any(HasRepeatedName),
        _ => false,
    };

    // The flow defaults' settings, which have no calendar: the action's other settings are checked with a stand-in.
    public IReadOnlyList<NodeSettingsProblem> CheckDefaults(JsonObject settings) => Check(settings, CheckedCalendar, CheckedCalendar);

    // One problem per issue, its field the setting's path in the template's settings ("daysAhead", "marks.unanswered").
    public IReadOnlyList<NodeSettingsProblem> Check(JsonObject settings, string calendarId, string calendarName)
    {
        var split = Split(settings, calendarId, calendarName);
        var problems = new List<NodeSettingsProblem>();
        problems.AddRange(split.Unknown.Select(name => new NodeSettingsProblem(name, NodeSettingsProblemCodes.Unknown, $"The template has no setting {name}.")));
        problems.AddRange(Type(Microsoft365CalendarChangesNodeType.TypeKey).Validate(split.Trigger));
        problems.AddRange(Type(CalendarShapeNodeType.TypeKey).Validate(split.Shape));
        problems.AddRange(Type(GoogleCalendarMirrorNodeType.TypeKey).Validate(split.Action));
        problems.AddRange(FlowSettings.Declaration.Validate(split.Flow));
        return problems;
    }

    // The checked flow defaults as one change of the stored row.
    public FlowDefaultsChange ReadDefaults(JsonObject settings, int titleRetentionDays)
    {
        var split = Split(settings, CheckedCalendar, CheckedCalendar);
        var action = GoogleCalendarMirrorSettings.Read(split.Action);
        return new FlowDefaultsChange(
            Microsoft365CalendarChangesSettings.Read(split.Trigger),
            CalendarShapeSettings.Read(split.Shape),
            action.Reminders,
            action.MarkerEnabled,
            action.MarkerDelayMinutes,
            FlowSettings.Read(split.Flow),
            titleRetentionDays);
    }

    // The definition of a new flow from checked settings: the trigger on the source connection, the shape, and the
    // action on the target connection with its calendar.
    public FlowDefinition Build(Guid sourceConnectionId, Guid targetConnectionId, string calendarId, string calendarName, JsonObject settings)
    {
        var split = Split(settings, calendarId, calendarName);
        return new FlowDefinition(
            [
                new FlowNode(SourceNodeId, Microsoft365CalendarChangesNodeType.TypeKey, sourceConnectionId, split.Trigger, new NodePosition(0, 0)),
                new FlowNode(ShapeNodeId, CalendarShapeNodeType.TypeKey, null, split.Shape, new NodePosition(NodeSpacing, 0)),
                new FlowNode(TargetNodeId, GoogleCalendarMirrorNodeType.TypeKey, targetConnectionId, split.Action, new NodePosition(2 * NodeSpacing, 0)),
            ],
            [new FlowEdge(SourceNodeId, ShapeNodeId), new FlowEdge(ShapeNodeId, TargetNodeId)],
            split.Flow);
    }

    private static void Merge(JsonObject target, JsonElement overrides)
    {
        foreach (var property in overrides.EnumerateObject())
        {
            if (target[property.Name] is JsonObject group && property.Value.ValueKind is JsonValueKind.Object)
            {
                Merge(group, property.Value);
            }
            else
            {
                target[property.Name] = JsonNode.Parse(property.Value.GetRawText());
            }
        }
    }

    // Each setting goes to the node that declares a default under its name, the guard to the flow's settings.
    private SplitSettings Split(JsonObject settings, string calendarId, string calendarName)
    {
        var trigger = new JsonObject();
        var shape = new JsonObject();
        var action = new JsonObject
        {
            [GoogleCalendarMirrorSettings.CalendarIdName] = calendarId,
            [GoogleCalendarMirrorSettings.CalendarNameName] = calendarName,
        };
        var flow = new JsonObject();
        var unknown = new List<string>();
        var owners = new (JsonObject Settings, JsonElement Defaults)[]
        {
            (trigger, Type(Microsoft365CalendarChangesNodeType.TypeKey).DefaultSettings),
            (shape, Type(CalendarShapeNodeType.TypeKey).DefaultSettings),
            (action, Type(GoogleCalendarMirrorNodeType.TypeKey).DefaultSettings),
            (flow, FlowSettings.Declaration.Defaults),
        };
        foreach (var (name, value) in settings)
        {
            var owner = Array.Find(owners, candidate => candidate.Defaults.TryGetProperty(name, out _));
            if (owner.Settings is null)
            {
                unknown.Add(name);
                continue;
            }

            owner.Settings[name] = value?.DeepClone();
        }

        return new SplitSettings(Element(trigger), Element(shape), Element(action), Element(flow), unknown);
    }

    private INodeType Type(string key) =>
        _catalogue.Find(key) ?? throw new InvalidOperationException($"The node type {key} of the template is not registered.");

    private static JsonElement Element(JsonObject settings) => JsonSerializer.SerializeToElement(settings);

    private sealed record SplitSettings(JsonElement Trigger, JsonElement Shape, JsonElement Action, JsonElement Flow, IReadOnlyList<string> Unknown);
}

// The flow defaults after a change, as the template's checked settings give them.
internal sealed record FlowDefaultsChange(
    Microsoft365CalendarChangesSettings Window,
    CalendarShapeSettings Shape,
    ReminderMode Reminders,
    bool MarkerEnabled,
    int MarkerDelayMinutes,
    FlowSettings Flow,
    int TitleRetentionDays);

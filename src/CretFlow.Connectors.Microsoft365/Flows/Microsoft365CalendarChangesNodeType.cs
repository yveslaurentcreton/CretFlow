using System.Text.Json;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Flows;

namespace CretFlow.Connectors.Microsoft365.Flows;

// The trigger of the calendar mirror: the changes of the default calendar of a Microsoft 365 account, inside a window
// of days back and days ahead (REQ-019, REQ-020). Its run behaviour (ITriggerNode) is added to this class by S-045.
public sealed class Microsoft365CalendarChangesNodeType : INodeType
{
    public const string TypeKey = "microsoft365.calendar.changes";

    // REQ-019: the MVP reads only the default calendar, and the settings say so.
    public const string Description = "Reads the default calendar of the connected Microsoft 365 account only. Appointments in its other calendars are not read.";

    private static readonly NodeSettingsDeclaration Declaration = new(Description,
    [
        new IntegerSetting(Microsoft365CalendarChangesSettings.DaysBackName, "Days back", Default: 7, Minimum: 0, Maximum: 90),
        new IntegerSetting(Microsoft365CalendarChangesSettings.DaysAheadName, "Days ahead", Default: 120, Minimum: 1, Maximum: 365),
        new IntegerSetting(Microsoft365CalendarChangesSettings.IntervalMinutesName, "Interval in minutes", Default: 2, Minimum: 1, Maximum: 1440),
    ]);

    public string Key => TypeKey;

    public NodeKind Kind => NodeKind.Trigger;

    public string? ConnectionProvider => ProviderKeys.Microsoft365;

    public JsonElement SettingsSchema => Declaration.Schema;

    public JsonElement DefaultSettings => Declaration.Defaults;

    public IReadOnlyList<NodeSettingsProblem> Validate(JsonElement settings) => Declaration.Validate(settings);
}

// The settings of a node that passed validation.
public sealed record Microsoft365CalendarChangesSettings(int DaysBack, int DaysAhead, int IntervalMinutes)
{
    public const string DaysBackName = "daysBack";
    public const string DaysAheadName = "daysAhead";
    public const string IntervalMinutesName = "intervalMinutes";

    public static Microsoft365CalendarChangesSettings Read(JsonElement settings) => new(
        settings.GetProperty(DaysBackName).GetInt32(),
        settings.GetProperty(DaysAheadName).GetInt32(),
        settings.GetProperty(IntervalMinutesName).GetInt32());
}

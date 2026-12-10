using System.Text.Json;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Flows;

// The settings of the flow as a whole, beside its nodes': the mass-deletion guard's threshold, the larger of a number
// of events and a percentage of the active links inside the window (REQ-028).
internal sealed record FlowSettings(int GuardMinimum, int GuardPercent)
{
    public const string GuardName = "guard";
    public const string MinimumName = "minimum";
    public const string PercentName = "percent";

    public static readonly NodeSettingsDeclaration Declaration = new("The settings of the flow as a whole.",
    [
        new GroupSetting(GuardName, "Mass-deletion guard",
        [
            new IntegerSetting(MinimumName, "Removals that always pass", Default: 20, Minimum: 1, Maximum: 10_000),
            new IntegerSetting(PercentName, "Percent of the mirrored events in the window", Default: 25, Minimum: 1, Maximum: 100),
        ]),
    ]);

    public static FlowSettings Read(JsonElement settings)
    {
        var guard = settings.GetProperty(GuardName);
        return new(guard.GetProperty(MinimumName).GetInt32(), guard.GetProperty(PercentName).GetInt32());
    }
}

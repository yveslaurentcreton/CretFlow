using System.Text.Json;
using CretFlow.Api.Flows;

namespace CretFlow.Api.Runs;

// When a flow is due next and when its next re-baseline is, each with jitter, so that flows that were enabled together
// spread their requests over time (REQ-043, REQ-025). Both are taken from when the run ends.
internal static class DueTimes
{
    public const string IntervalMinutesSetting = "intervalMinutes";

    // Up to 25 percent of the interval earlier or later.
    public const double IntervalJitter = 0.25;

    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan RebaselineInterval = TimeSpan.FromHours(24);
    public static readonly TimeSpan RebaselineJitter = TimeSpan.FromHours(2);

    public static DateTime Next(DateTime now, TimeSpan interval, Random random) => now + (interval * (1 + (IntervalJitter * Spread(random))));

    public static DateTime NextRebaseline(DateTime now, Random random) => now + RebaselineInterval + (RebaselineJitter * Spread(random));

    // The interval of a definition: its trigger's intervalMinutes setting, or 2 minutes when it has none. The trigger is
    // the one node no edge leads to; a definition without exactly one such node, or one that does not read, has the
    // default.
    public static TimeSpan IntervalOf(Func<FlowDefinition> definition)
    {
        FlowDefinition read;
        try
        {
            read = definition();
        }
        catch (JsonException)
        {
            return DefaultInterval;
        }

        var starts = read.Nodes.Where(node => read.Edges.All(edge => edge.To != node.Id)).Take(2).ToList();
        return starts is [var trigger] ? Interval(trigger.Settings) : DefaultInterval;
    }

    public static TimeSpan Interval(JsonElement triggerSettings) =>
        triggerSettings.ValueKind is JsonValueKind.Object
        && triggerSettings.TryGetProperty(IntervalMinutesSetting, out var interval)
        && interval.ValueKind is JsonValueKind.Number
        && interval.TryGetInt32(out var minutes)
        && minutes > 0
            ? TimeSpan.FromMinutes(minutes)
            : DefaultInterval;

    // From -1 to 1, evenly.
    private static double Spread(Random random) => (random.NextDouble() * 2) - 1;
}

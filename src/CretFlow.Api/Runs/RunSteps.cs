namespace CretFlow.Api.Runs;

// One step of a run. Once a step ends the run (a stop, a failed read), only the steps that record it still run.
internal interface IRunStep
{
    bool RunsAfterEnd => false;

    Task RunAsync(RunState run, CancellationToken cancellationToken);
}

// The steps of a run, in order. A later story adds a step with its class and one line here: the retries after the read
// (S-026), the reconcile after the shape (S-025), the target check after the apply (S-048).
internal static class RunSteps
{
    public static readonly IReadOnlyList<Type> InOrder =
    [
        typeof(LoadFlowStep),
        typeof(ReadStep),
        typeof(ShapeStep),
        typeof(GuardStep),
        typeof(ApplyStep),
        typeof(FinishStep),
    ];

    public static IServiceCollection AddRunSteps(this IServiceCollection services)
    {
        foreach (var step in InOrder)
        {
            services.AddScoped(step);
        }

        return services;
    }
}

// Passes every batch on unchanged; the mass-deletion guard of S-025 replaces it.
internal sealed class GuardStep : IRunStep
{
    public Task RunAsync(RunState run, CancellationToken cancellationToken) => Task.CompletedTask;
}

// When a flow is due next and when its next re-baseline is. S-021 replaces both with its jittered DueTimes.
internal static class RunSchedule
{
    public const string IntervalMinutesSetting = "intervalMinutes";
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan RebaselineInterval = TimeSpan.FromHours(24);

    // The trigger's interval setting when it has one, from the end of the run.
    public static DateTime NextDueAt(DateTime finishedAt, System.Text.Json.JsonElement triggerSettings) =>
        finishedAt + (triggerSettings.ValueKind is System.Text.Json.JsonValueKind.Object
            && triggerSettings.TryGetProperty(IntervalMinutesSetting, out var interval)
            && interval.ValueKind is System.Text.Json.JsonValueKind.Number
            && interval.TryGetInt32(out var minutes)
            && minutes > 0
                ? TimeSpan.FromMinutes(minutes)
                : DefaultInterval);

    public static DateTime NextRebaselineAt(DateTime rebaselinedAt) => rebaselinedAt + RebaselineInterval;
}

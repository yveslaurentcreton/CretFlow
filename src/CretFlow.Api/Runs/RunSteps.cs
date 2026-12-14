namespace CretFlow.Api.Runs;

// One step of a run. Once a step ends the run (a stop, a failed read), only the steps that record it still run.
internal interface IRunStep
{
    bool RunsAfterEnd => false;

    Task RunAsync(RunState run, CancellationToken cancellationToken);
}

// The steps of a run, in order. A later story adds a step with its class and one line here: the retries after the read
// (S-026), the reconcile after the shape (S-025), the target check after the apply (S-048), the connections' tokens
// before the read (S-046).
internal static class RunSteps
{
    public static readonly IReadOnlyList<Type> InOrder =
    [
        typeof(LoadFlowStep),
        typeof(ConnectionsStep),
        typeof(ReadStep),
        typeof(RetryStep),
        typeof(ShapeStep),
        typeof(ReconcileStep),
        typeof(GuardStep),
        typeof(ApplyStep),
        typeof(TargetCheckStep),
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

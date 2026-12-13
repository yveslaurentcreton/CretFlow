using System.Text.Json;
using CretFlow.Api.Flows;
using CretFlow.Connectors.Flows;

namespace CretFlow.Api.Runs;

// The mass-deletion guard (REQ-028), before anything of the batch is applied. It counts every removal the batch would
// apply: confirmed removals and items the shape filters out, each with an active link, and the reconcile's candidates
// before any confirmation read. The threshold is the larger of the flow's guard minimum and its percentage of the
// active links that overlap the batch's window, rounded up. Above it, the run is held, unless the owner waived the guard
// for the removals an earlier run held and the others are within the threshold: nothing is applied, and the finish keeps the cursor, marks the links, pauses the flow and raises one
// attention item. Otherwise the reconcile goes on: the retirements are saved, each candidate is confirmed with a read,
// and what the reads give joins the batch after its other items.
internal sealed partial class GuardStep(ILinkRepository links, ReconcileConfirmation confirmation, ILogger<GuardStep> logger) : IRunStep
{
    private readonly ILinkRepository _links = links;
    private readonly ReconcileConfirmation _confirmation = confirmation;
    private readonly ILogger<GuardStep> _logger = logger;

    public async Task RunAsync(RunState run, CancellationToken cancellationToken)
    {
        var settings = run.Guard.Settings;
        var removing = run.Items
            .Where(item => item.Source is SourceRemoval || (item.Source is SourceUpsert && item.Shape is FilteredOut))
            .Select(item => item.Source.SourceKey)
            .ToList();
        var linked = removing.Count == 0 ? [] : await _links.ListActiveAsync(run.FlowId, removing, CancellationToken.None);
        var count = linked.Count + run.Guard.Candidates.Count;

        // The owner's "Remove them" approves the removals the guard held, which their links still mark, and no others: a
        // waived run whose batch brings more removals than the threshold beside them is held again.
        var unapproved = run.Guard.Waived
            ? linked.Count(link => !link.IsHeld) + run.Guard.Candidates.Count(link => !link.IsHeld)
            : count;

        // The threshold is never below the minimum: a count within it needs no count of the links.
        if (count > settings.GuardMinimum)
        {
            var inside = await _links.CountActiveOverlappingAsync(run.FlowId, run.Batch!.Window, CancellationToken.None);
            var threshold = Threshold(settings, inside);
            if (count > threshold)
            {
                if (unapproved > threshold)
                {
                    run.Guard.Count = count;
                    run.Guard.Threshold = threshold;
                    run.Guard.HeldLinkIds = [.. linked.Select(link => link.Id), .. run.Guard.Candidates.Select(link => link.Id)];
                    run.Hold();
                    LogHeld(_logger, run.FlowId, run.Run.Id, count, threshold);
                    return;
                }

                LogWaived(_logger, run.FlowId, run.Run.Id, count, threshold);
            }
        }

        await _confirmation.RunAsync(run, cancellationToken);
    }

    // The larger of the minimum and the percentage of the links inside the window, rounded up.
    public static int Threshold(FlowSettings settings, int activeInside) =>
        Math.Max(settings.GuardMinimum, (int)(((long)settings.GuardPercent * activeInside + 99) / 100));

    [LoggerMessage(Level = LogLevel.Warning, Message = "Run {RunId} of flow {FlowId} held {Count} removals above the guard's threshold of {Threshold}; nothing is applied and the flow waits for the owner")]
    private static partial void LogHeld(ILogger logger, Guid flowId, Guid runId, int count, int threshold);

    [LoggerMessage(Level = LogLevel.Information, Message = "Run {RunId} of flow {FlowId} applies {Count} removals above the guard's threshold of {Threshold}, as the owner chose")]
    private static partial void LogWaived(ILogger logger, Guid flowId, Guid runId, int count, int threshold);
}

// What the reconcile found and what the guard decided, for the steps after it.
internal sealed class GuardState
{
    // Active links the snapshot lacks that ended before its window: retired once the guard passed.
    public List<ActiveLink> Retirements { get; } = [];

    // Active links the snapshot lacks inside its window: counted by the guard, then confirmed with a read.
    public List<ActiveLink> Candidates { get; } = [];

    // The flow's guard settings as the run loaded them.
    public FlowSettings Settings { get; private set; } = Defaults;

    // The owner chose "Remove them": this run applies the removals the guard held whatever their count, and holds
    // again only when the others are above the threshold; the finish clears the waiver once the run moved the cursor,
    // or when it held again.
    public bool Waived { get; private set; }

    public int Count { get; set; }

    public int Threshold { get; set; }

    public IReadOnlyList<Guid> HeldLinkIds { get; set; } = [];

    private static FlowSettings Defaults => new(FlowDefaults.Initial().GuardMinimum, FlowDefaults.Initial().GuardPercent);

    // Read with the flow at the run's load, so the run reads its flow no more often than before.
    public void Load(Flow flow)
    {
        Settings = SettingsOf(flow);
        Waived = flow.GuardWaivedForNextRun;
    }

    // The flow's own guard settings; the template's defaults for a definition without them.
    private static FlowSettings SettingsOf(Flow flow)
    {
        try
        {
            if (flow.Definition.Settings is { ValueKind: JsonValueKind.Object } settings && settings.TryGetProperty(FlowSettings.GuardName, out _))
            {
                return FlowSettings.Read(settings);
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            // A definition the validator would refuse; the defaults hold.
        }

        return Defaults;
    }
}

namespace CretFlow.Api.Flows;

// A named, versioned definition of nodes, with the states of the flow's diagram in the architecture. "Running" is not
// a state here: it is the run executor's in-memory state of a run in progress, so a crash never leaves a flow running.
// A transition the diagram does not have throws FlowTransitionException, which the endpoints answer with 409.
internal sealed class Flow
{
    public const int NameMaximumLength = 60;

    private Flow()
    {
    }

    public Guid Id { get; private set; }

    // Advanced by the database context on every save that changes the flow, and checked by it: a save of a flow that
    // changed since it was read throws ConcurrentUpdateException and stores nothing.
    public long Version { get; private set; }

    public string Name { get; private set; } = "";

    public FlowState State { get; private set; }

    public PauseReason? PauseReason { get; private set; }

    public DateTime? PausedAt { get; private set; }

    public string DefinitionJson { get; private set; } = "";

    public long DefinitionVersion { get; private set; }

    public DateTime DefinitionSavedAt { get; private set; }

    // The trigger's position, opaque to the kernel; null before the first batch was applied.
    public string? CursorJson { get; private set; }

    public DateTime? LastRebaselineAt { get; private set; }

    public DateTime? NextRebaselineAt { get; private set; }

    public DateTime? NextDueAt { get; private set; }

    public DateTime? LastRunAt { get; private set; }

    public DateTime? LastSuccessAt { get; private set; }

    // When the owner last enabled the flow: a flow that never had a successful run since then is late counted from here
    // (S-039), and so is one whose last success is older, so that a flow enabled again is not late at once.
    public DateTime? EnabledAt { get; private set; }

    public bool GuardWaivedForNextRun { get; private set; }

    // The stop marker on the target calendar (REQ-078): its event id, the day it shows and the generation of its id.
    public string? MarkerEventId { get; private set; }

    public DateOnly? MarkerDate { get; private set; }

    public int MarkerGeneration { get; private set; }

    public DeletionChoice? DeletionChoice { get; private set; }

    public DateTime CreatedAt { get; private set; }

    public FlowDefinition Definition => FlowDefinition.FromJson(DefinitionJson);

    // Created disabled at version 1: the owner enables it after reviewing it (REQ-015).
    public static Flow Create(Guid id, string name, FlowDefinition definition, DateTime now)
    {
        return new Flow
        {
            Id = id,
            Name = CheckedName(name),
            State = FlowState.Disabled,
            DefinitionJson = definition.ToJson(),
            DefinitionVersion = 1,
            DefinitionSavedAt = now,
            CreatedAt = now,
        };
    }

    public void Enable(DateTime now)
    {
        Require(FlowTransition.Enable, FlowState.Disabled);
        State = FlowState.Active;
        EnabledAt = now;
    }

    public void Disable()
    {
        Require(FlowTransition.Disable, FlowState.Active, FlowState.Paused);
        State = FlowState.Disabled;
        ClearPause();
    }

    // A run that stopped: re-authorization needed, Google usage limit, target calendar missing, removals held, a
    // definition that cannot run.
    public void Pause(PauseReason reason, DateTime now)
    {
        Require(FlowTransition.Pause, FlowState.Active);
        State = FlowState.Paused;
        PauseReason = reason;
        PausedAt = now;
    }

    // The owner resolved the attention item, or the connection the flow was paused for is connected again.
    public void Resume()
    {
        Require(FlowTransition.Resume, FlowState.Paused);
        State = FlowState.Active;
        ClearPause();
    }

    // The owner chose "Remove them" for removals the guard held: the next run applies them whatever their count, while
    // other removals still count (REQ-028). The run clears it once it moved the cursor, or when it held again.
    public void WaiveGuardForNextRun() => GuardWaivedForNextRun = true;

    public void ClearGuardWaiver() => GuardWaivedForNextRun = false;

    // Remove: from any state but Deleting, the mirrors are removed before the flow is deleted. Keep: only a disabled
    // flow, or one whose removal is stuck, and the caller then deletes the flow; an active or paused flow is disabled
    // first.
    public void StartDeleting(DeletionChoice choice)
    {
        if (choice is Flows.DeletionChoice.Remove)
        {
            Require(FlowTransition.StartDeletingRemove, FlowState.Disabled, FlowState.Active, FlowState.Paused);
        }
        else
        {
            Require(FlowTransition.StartDeletingKeep, FlowState.Disabled, FlowState.Deleting);
        }

        State = FlowState.Deleting;
        DeletionChoice = choice;
        ClearPause();
    }

    // A removal of the mirrors that is not stuck: the scheduler starts the deletion run once the due time has passed.
    // Stuck, it has no due time, and only the owner's retry makes it due again.
    public bool IsDeletionStuck => State is FlowState.Deleting && NextDueAt is null;

    // The removal of the mirrors is due at the given time: now after "remove" and when the owner retries a stuck removal.
    public void DeletionDue(DateTime dueAt)
    {
        RequireRemoval();
        NextDueAt = dueAt;
    }

    // The removal stopped or failed: the flow stays Deleting and is not started again until the owner retries.
    public void DeletionStuck()
    {
        RequireRemoval();
        NextDueAt = null;
    }

    // Saves a definition that passed FlowDefinitionValidator. A definition that differs only in node positions keeps
    // the version (REQ-016); any other change raises it by one and returns the earlier version to keep.
    public FlowVersion? SaveDefinition(FlowDefinition definition, DateTime now)
    {
        Require(FlowTransition.SaveDefinition, FlowState.Disabled, FlowState.Active, FlowState.Paused);
        if (Definition.ContentEquals(definition))
        {
            DefinitionJson = definition.ToJson();
            return null;
        }

        var earlier = new FlowVersion(Id, DefinitionVersion, DefinitionSavedAt, DefinitionJson);
        DefinitionJson = definition.ToJson();
        DefinitionVersion++;
        DefinitionSavedAt = now;
        return earlier;
    }

    // The owner renames the flow (S-054), by the rule of its creation. The name is not part of the definition, so the
    // definition keeps its version and no earlier version is kept; a run keeps the name it ran under.
    public void Rename(string name)
    {
        Require(FlowTransition.SaveDefinition, FlowState.Disabled, FlowState.Active, FlowState.Paused);
        Name = CheckedName(name);
    }

    // The end of a run, in any state: a run that paused the flow, or one the owner disabled meanwhile, still ends.
    public void RecordRun(DateTime finishedAt, bool succeeded, DateTime nextDueAt)
    {
        LastRunAt = finishedAt;
        if (succeeded)
        {
            LastSuccessAt = finishedAt;
        }

        NextDueAt = nextDueAt;
    }

    // The stop marker (S-039) is about to be written under this id: saved before the write, so that a marker that reached
    // Google is always known, whatever stops the process in between. Its day is set once Google answered.
    public void MarkerIntended(string eventId, int generation)
    {
        ArgumentException.ThrowIfNullOrEmpty(eventId);
        ArgumentOutOfRangeException.ThrowIfNegative(generation);
        MarkerEventId = eventId;
        MarkerGeneration = generation;
        MarkerDate = null;
    }

    // Google holds the marker for this day.
    public void MarkerShown(DateOnly date)
    {
        if (MarkerEventId is null)
        {
            throw new InvalidOperationException("A marker is shown only after it was intended.");
        }

        MarkerDate = date;
    }

    // The marker is gone from Google (deleted, or its calendar is gone). The next one starts at the next generation, so
    // that it does not meet the cancelled id that Google keeps.
    public void MarkerRemoved()
    {
        if (MarkerEventId is null)
        {
            return;
        }

        MarkerEventId = null;
        MarkerDate = null;
        MarkerGeneration++;
    }

    // The owner wants the next run now: after a resume, after a decision on held removals, or to try abandoned items
    // again.
    public void MakeDue(DateTime now) => NextDueAt = now;

    // Stores the trigger's new cursor once every item of its batch is applied or in the retry set. After a
    // re-baseline, both of its times are given; otherwise neither.
    public void MoveCursor(string cursorJson, DateTime? rebaselinedAt, DateTime? nextRebaselineAt)
    {
        if (rebaselinedAt is null != nextRebaselineAt is null)
        {
            throw new ArgumentException("A re-baseline gives both its time and the next one, or neither.", nameof(nextRebaselineAt));
        }

        CursorJson = cursorJson;
        if (rebaselinedAt is { } at)
        {
            LastRebaselineAt = at;
            NextRebaselineAt = nextRebaselineAt;
        }
    }

    private static string CheckedName(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length is 0 or > NameMaximumLength)
        {
            throw new ArgumentException($"A flow's name has 1 to {NameMaximumLength} characters.", nameof(name));
        }

        return trimmed;
    }

    private void Require(FlowTransition transition, params FlowState[] allowed)
    {
        if (!allowed.Contains(State))
        {
            throw new FlowTransitionException(State, transition);
        }
    }

    private void RequireRemoval()
    {
        if (State is not FlowState.Deleting || DeletionChoice is not Flows.DeletionChoice.Remove)
        {
            throw new FlowTransitionException(State, FlowTransition.StartDeletingRemove);
        }
    }

    private void ClearPause()
    {
        PauseReason = null;
        PausedAt = null;
    }
}

internal enum FlowState
{
    Disabled,
    Active,
    Paused,
    Deleting,
}

internal enum PauseReason
{
    RemovalsHeld,
    GoogleQuota,
    SourceReauthorization,
    TargetReauthorization,
    TargetCalendarMissing,

    // A run found that the stored definition cannot run, for example a node type that is gone (S-046).
    DefinitionNotRunnable,
}

internal enum DeletionChoice
{
    Remove,
    Keep,
}

internal enum FlowTransition
{
    Enable,
    Disable,
    Pause,
    Resume,
    StartDeletingRemove,
    StartDeletingKeep,
    SaveDefinition,
}

// A transition the flow's state diagram does not allow from the flow's state; the endpoints answer 409.
internal sealed class FlowTransitionException(FlowState state, FlowTransition transition)
    : InvalidOperationException($"A flow that is {state} does not allow {transition}.")
{
    public FlowState State { get; } = state;

    public FlowTransition Transition { get; } = transition;
}

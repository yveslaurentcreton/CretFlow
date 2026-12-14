using CretFlow.Api.Flows;

namespace CretFlow.Api.Tests.Flows;

// The transitions of the flow's state diagram in the architecture, each allowed one and each illegal one, and the
// versioning of its definition (REQ-016).
public sealed class FlowTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid SourceId = new("00000000-0000-0000-0000-000000000011");
    private static readonly Guid TargetId = new("00000000-0000-0000-0000-000000000012");

    public static TheoryData<string, string> IllegalTransitions => new()
    {
        { "Disabled", nameof(Flow.Disable) },
        { "Disabled", nameof(Flow.Pause) },
        { "Disabled", nameof(Flow.Resume) },
        { "Active", nameof(Flow.Enable) },
        { "Active", nameof(Flow.Resume) },
        { "Active", "StartDeletingKeep" },
        { "Paused", nameof(Flow.Enable) },
        { "Paused", nameof(Flow.Pause) },
        { "Paused", "StartDeletingKeep" },
        { "Deleting", nameof(Flow.Enable) },
        { "Deleting", nameof(Flow.Disable) },
        { "Deleting", nameof(Flow.Pause) },
        { "Deleting", nameof(Flow.Resume) },
        { "Deleting", "StartDeletingRemove" },
        { "Deleting", nameof(Flow.SaveDefinition) },
    };

    [Fact]
    public void Create_ValidNameAndDefinition_IsDisabledAtVersionOne()
    {
        // Act
        var flow = Flow.Create(Guid.NewGuid(), "  Contoso mirror ", Definition(), Now);

        // Assert
        Assert.Equal(FlowState.Disabled, flow.State);
        Assert.Equal("Contoso mirror", flow.Name);
        Assert.Equal(1, flow.DefinitionVersion);
        Assert.Equal(Now, flow.DefinitionSavedAt);
        Assert.Null(flow.PauseReason);
        Assert.Null(flow.CursorJson);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("A name of sixty-one characters, which is one more than allowed")]
    public void Create_NameOutsideOneToSixtyCharacters_Throws(string name) =>
        Assert.Throws<ArgumentException>(() => Flow.Create(Guid.NewGuid(), name, Definition(), Now));

    [Fact]
    public void Enable_Disabled_IsActive()
    {
        // Arrange
        var flow = InState(FlowState.Disabled);

        // Act
        flow.Enable(Now);

        // Assert
        Assert.Equal(FlowState.Active, flow.State);
    }

    [Fact]
    public void Disable_Active_IsDisabled()
    {
        // Arrange
        var flow = InState(FlowState.Active);

        // Act
        flow.Disable();

        // Assert
        Assert.Equal(FlowState.Disabled, flow.State);
    }

    [Fact]
    public void Pause_Active_IsPausedWithReasonAndTime()
    {
        // Arrange
        var flow = InState(FlowState.Active);

        // Act
        flow.Pause(PauseReason.RemovalsHeld, Now.AddMinutes(5));

        // Assert
        Assert.Equal(FlowState.Paused, flow.State);
        Assert.Equal(PauseReason.RemovalsHeld, flow.PauseReason);
        Assert.Equal(Now.AddMinutes(5), flow.PausedAt);
    }

    [Theory]
    [InlineData("RemovalsHeld")]
    [InlineData("GoogleQuota")]
    [InlineData("SourceReauthorization")]
    [InlineData("TargetReauthorization")]
    [InlineData("TargetCalendarMissing")]
    public void Resume_PausedForAnyReason_IsActiveWithoutReason(string reason)
    {
        // Arrange
        var flow = InState(FlowState.Active);
        flow.Pause(Enum.Parse<PauseReason>(reason), Now);

        // Act
        flow.Resume();

        // Assert
        Assert.Equal(FlowState.Active, flow.State);
        Assert.Null(flow.PauseReason);
        Assert.Null(flow.PausedAt);
    }

    [Fact]
    public void Disable_Paused_IsDisabledWithoutReason()
    {
        // Arrange
        var flow = InState(FlowState.Paused);

        // Act
        flow.Disable();

        // Assert
        Assert.Equal(FlowState.Disabled, flow.State);
        Assert.Null(flow.PauseReason);
        Assert.Null(flow.PausedAt);
    }

    [Theory]
    [InlineData("Disabled")]
    [InlineData("Active")]
    [InlineData("Paused")]
    public void StartDeleting_RemoveFromDisabledActiveOrPaused_IsDeletingWithRemove(string state)
    {
        // Arrange
        var flow = InState(Enum.Parse<FlowState>(state));

        // Act
        flow.StartDeleting(DeletionChoice.Remove);

        // Assert
        Assert.Equal(FlowState.Deleting, flow.State);
        Assert.Equal(DeletionChoice.Remove, flow.DeletionChoice);
        Assert.Null(flow.PauseReason);
    }

    [Fact]
    public void StartDeleting_KeepFromDisabled_IsDeletingWithKeep()
    {
        // Arrange
        var flow = InState(FlowState.Disabled);

        // Act
        flow.StartDeleting(DeletionChoice.Keep);

        // Assert
        Assert.Equal(FlowState.Deleting, flow.State);
        Assert.Equal(DeletionChoice.Keep, flow.DeletionChoice);
    }

    // The diagram's "removal stuck, owner switches to keep".
    [Fact]
    public void StartDeleting_KeepWhileRemoving_SwitchesToKeep()
    {
        // Arrange
        var flow = InState(FlowState.Deleting);

        // Act
        flow.StartDeleting(DeletionChoice.Keep);

        // Assert
        Assert.Equal(FlowState.Deleting, flow.State);
        Assert.Equal(DeletionChoice.Keep, flow.DeletionChoice);
    }

    [Theory]
    [MemberData(nameof(IllegalTransitions))]
    public void Transition_NotInTheDiagram_ThrowsAndChangesNothing(string state, string transition)
    {
        // Arrange
        var flow = InState(Enum.Parse<FlowState>(state));
        var before = (flow.State, flow.PauseReason, flow.DeletionChoice, flow.DefinitionVersion, flow.DefinitionJson);

        // Act
        var exception = Assert.Throws<FlowTransitionException>(() => Apply(flow, transition));

        // Assert
        Assert.Equal(Enum.Parse<FlowState>(state), exception.State);
        Assert.Equal(before, (flow.State, flow.PauseReason, flow.DeletionChoice, flow.DefinitionVersion, flow.DefinitionJson));
    }

    [Theory]
    [InlineData("Disabled")]
    [InlineData("Active")]
    [InlineData("Paused")]
    public void SaveDefinition_ChangedSettingInAnyStateButDeleting_RaisesTheVersionAndReturnsTheEarlierOne(string state)
    {
        // Arrange
        var flow = InState(Enum.Parse<FlowState>(state));
        var earlierJson = flow.DefinitionJson;

        // Act
        var earlier = flow.SaveDefinition(Definition(daysAhead: 90), Now.AddHours(1));

        // Assert
        Assert.NotNull(earlier);
        Assert.Equal((flow.Id, 1L, Now, earlierJson), (earlier.FlowId, earlier.Version, earlier.SavedAt, earlier.DefinitionJson));
        Assert.Equal(2, flow.DefinitionVersion);
        Assert.Equal(Now.AddHours(1), flow.DefinitionSavedAt);
        Assert.Equal(Enum.Parse<FlowState>(state), flow.State);
        Assert.True(flow.Definition.ContentEquals(Definition(daysAhead: 90)));
    }

    [Fact]
    public void SaveDefinition_OnlyPositionsMoved_KeepsTheVersionAndStoresThePositions()
    {
        // Arrange
        var flow = InState(FlowState.Active);

        // Act
        var earlier = flow.SaveDefinition(Definition(shapeX: 300), Now.AddHours(1));

        // Assert
        Assert.Null(earlier);
        Assert.Equal(1, flow.DefinitionVersion);
        Assert.Equal(Now, flow.DefinitionSavedAt);
        Assert.Equal(300, flow.Definition.Nodes[1].Position.X);
    }

    [Fact]
    public void MoveCursor_AfterARebaseline_StoresTheCursorAndBothTimes()
    {
        // Arrange
        var flow = InState(FlowState.Active);

        // Act
        flow.MoveCursor("""{"deltaLink":"synthetic-delta-1"}""", Now, Now.AddDays(1));
        flow.MoveCursor("""{"deltaLink":"synthetic-delta-2"}""", null, null);

        // Assert
        Assert.Equal("""{"deltaLink":"synthetic-delta-2"}""", flow.CursorJson);
        Assert.Equal(Now, flow.LastRebaselineAt);
        Assert.Equal(Now.AddDays(1), flow.NextRebaselineAt);
    }

    [Fact]
    public void MoveCursor_OnlyOneRebaselineTime_Throws()
    {
        // Arrange
        var flow = InState(FlowState.Active);

        // Act and assert
        Assert.Throws<ArgumentException>(() => flow.MoveCursor("{}", Now, null));
        Assert.Null(flow.CursorJson);
    }

    [Fact]
    public void RecordRun_SucceededThenFailed_KeepsTheLastSuccess()
    {
        // Arrange
        var flow = InState(FlowState.Active);

        // Act
        flow.RecordRun(Now, succeeded: true, Now.AddMinutes(2));
        flow.RecordRun(Now.AddMinutes(2), succeeded: false, Now.AddMinutes(4));

        // Assert
        Assert.Equal(Now.AddMinutes(2), flow.LastRunAt);
        Assert.Equal(Now, flow.LastSuccessAt);
        Assert.Equal(Now.AddMinutes(4), flow.NextDueAt);
    }

    [Fact]
    public void ContentEquals_DifferentPositionsOnly_IsTrueAndAnyOtherDifferenceIsFalse()
    {
        // Arrange
        var definition = Definition();

        // Act and assert
        Assert.True(definition.ContentEquals(Definition(shapeX: 999)));
        Assert.False(definition.ContentEquals(Definition(daysAhead: 121)));
        Assert.False(definition.ContentEquals(Definition(guardMinimum: 21)));
        Assert.False(definition.ContentEquals(definition with { Edges = [.. definition.Edges.Reverse()] }));
    }

    private static Flow InState(FlowState state)
    {
        var flow = Flow.Create(Guid.NewGuid(), "Contoso mirror", Definition(), Now);
        switch (state)
        {
            case FlowState.Active:
                flow.Enable(Now);
                break;
            case FlowState.Paused:
                flow.Enable(Now);
                flow.Pause(PauseReason.GoogleQuota, Now);
                break;
            case FlowState.Deleting:
                flow.StartDeleting(DeletionChoice.Remove);
                break;
        }

        Assert.Equal(state, flow.State);
        return flow;
    }

    private static void Apply(Flow flow, string transition)
    {
        switch (transition)
        {
            case nameof(Flow.Enable):
                flow.Enable(Now);
                break;
            case nameof(Flow.Disable):
                flow.Disable();
                break;
            case nameof(Flow.Pause):
                flow.Pause(PauseReason.SourceReauthorization, Now);
                break;
            case nameof(Flow.Resume):
                flow.Resume();
                break;
            case "StartDeletingRemove":
                flow.StartDeleting(DeletionChoice.Remove);
                break;
            case "StartDeletingKeep":
                flow.StartDeleting(DeletionChoice.Keep);
                break;
            case nameof(Flow.SaveDefinition):
                flow.SaveDefinition(Definition(daysAhead: 90), Now);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(transition));
        }
    }

    private static FlowDefinition Definition(int daysAhead = 120, double shapeX = 240, int guardMinimum = 20)
    {
        var definition = FlowSeed.Definition(SourceId, TargetId);
        FlowSeed.NodeSettings(definition, "source")["daysAhead"] = daysAhead;
        definition["nodes"]![1]!["position"]!["x"] = shapeX;
        definition["settings"]!["guard"]!["minimum"] = guardMinimum;
        return FlowDefinition.FromJson(definition.ToJsonString());
    }
}

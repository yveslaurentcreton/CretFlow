using System.Text.Json;
using System.Text.Json.Nodes;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Google.Flows;
using CretFlow.Connectors.Microsoft365.Flows;

namespace CretFlow.Connectors.Tests.Flows;

// The settings of the connectors' node types: schema, defaults and validation from one declaration (REQ-015, REQ-016,
// REQ-019, REQ-020, REQ-078).
public sealed class NodeTypeSettingsTests
{
    private static readonly Microsoft365CalendarChangesNodeType Trigger = new();
    private static readonly GoogleCalendarMirrorNodeType Action = new();

    [Fact]
    public void Validate_TriggerDefaults_HasNoProblem()
    {
        // Act
        var problems = Trigger.Validate(Trigger.DefaultSettings);

        // Assert
        Assert.Empty(problems);
        Assert.Equal(new Microsoft365CalendarChangesSettings(7, 120, 2), Microsoft365CalendarChangesSettings.Read(Trigger.DefaultSettings));
    }

    [Theory]
    [InlineData("daysBack", 0)]
    [InlineData("daysBack", 90)]
    [InlineData("daysAhead", 1)]
    [InlineData("daysAhead", 365)]
    [InlineData("intervalMinutes", 1)]
    [InlineData("intervalMinutes", 1440)]
    public void Validate_TriggerSettingAtTheEdgeOfItsRange_HasNoProblem(string setting, int value) =>
        Assert.Empty(Trigger.Validate(TriggerSettings(setting, value)));

    [Theory]
    [InlineData("daysBack", -1, "0 to 90")]
    [InlineData("daysBack", 91, "0 to 90")]
    [InlineData("daysAhead", 0, "1 to 365")]
    [InlineData("daysAhead", 400, "1 to 365")]
    [InlineData("intervalMinutes", 0, "1 to 1440")]
    [InlineData("intervalMinutes", 1441, "1 to 1440")]
    public void Validate_TriggerSettingOutsideItsRange_NamesTheFieldAndTheRange(string setting, int value, string range)
    {
        // Act
        var problem = Assert.Single(Trigger.Validate(TriggerSettings(setting, value)));

        // Assert
        Assert.Equal((setting, NodeSettingsProblemCodes.OutOfRange), (problem.Field, problem.Code));
        Assert.Contains(range, problem.Message, StringComparison.Ordinal);
    }

    // A repeated setting is a problem of its own, whatever its values.
    [Fact]
    public void Validate_TriggerSettingsWithWrongTypesAndUnknownAndRepeatedSettings_HasOneProblemEach()
    {
        // Arrange
        var settings = Parse("""{ "daysBack": 7.5, "daysAhead": "120", "daysAhead": 120, "intervalMinutes": "2", "colour": "blue" }""");

        // Act
        var problems = Trigger.Validate(settings);

        // Assert
        Assert.Equal(
            [
                ("colour", NodeSettingsProblemCodes.Unknown),
                ("daysAhead", NodeSettingsProblemCodes.Duplicate),
                ("daysBack", NodeSettingsProblemCodes.WrongType),
                ("intervalMinutes", NodeSettingsProblemCodes.WrongType),
            ],
            problems.Select(problem => (problem.Field, problem.Code)).Order());
    }

    [Fact]
    public void Validate_SettingsThatAreNoObject_HasOneProblem()
    {
        // Act
        var problem = Assert.Single(Trigger.Validate(Parse("[]")));

        // Assert
        Assert.Equal(("", NodeSettingsProblemCodes.NotAnObject), (problem.Field, problem.Code));
    }

    // REQ-019, third scenario, the settings half.
    [Fact]
    public void SettingsSchema_Trigger_SaysThatOnlyTheDefaultCalendarIsReadAndGivesEachRange()
    {
        // Act
        var schema = Trigger.SettingsSchema;

        // Assert
        Assert.Equal(NodeKind.Trigger, Trigger.Kind);
        Assert.Equal("microsoft365", Trigger.ConnectionProvider);
        Assert.Contains("default calendar", schema.GetProperty("description").GetString(), StringComparison.Ordinal);
        Assert.Contains("other calendars are not read", schema.GetProperty("description").GetString(), StringComparison.Ordinal);
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        var daysAhead = schema.GetProperty("properties").GetProperty("daysAhead");
        Assert.Equal(("integer", 1, 365, 120), (daysAhead.GetProperty("type").GetString(), daysAhead.GetProperty("minimum").GetInt32(), daysAhead.GetProperty("maximum").GetInt32(), daysAhead.GetProperty("default").GetInt32()));
        Assert.Equal(["daysBack", "daysAhead", "intervalMinutes"], schema.GetProperty("required").EnumerateArray().Select(name => name.GetString()));
    }

    [Fact]
    public void Validate_ActionDefaultsWithTheConnectionsCalendar_HasNoProblem()
    {
        // Arrange
        var settings = ActionSettings();

        // Act
        var problems = Action.Validate(settings);

        // Assert
        Assert.Empty(problems);
        Assert.Equal(new GoogleCalendarMirrorSettings("synthetic-calendar-1", "Clients", ReminderMode.None, true, 30), GoogleCalendarMirrorSettings.Read(settings));
    }

    [Fact]
    public void Validate_ActionDefaultsAlone_RequireTheCalendar()
    {
        // Act
        var problems = Action.Validate(Action.DefaultSettings);

        // Assert
        Assert.Equal(
            [("calendarId", NodeSettingsProblemCodes.Required), ("calendarName", NodeSettingsProblemCodes.Required)],
            problems.Select(problem => (problem.Field, problem.Code)));
    }

    [Theory]
    [InlineData("calendarId", "\"\"", NodeSettingsProblemCodes.OutOfRange)]
    [InlineData("calendarName", "\"   \"", NodeSettingsProblemCodes.OutOfRange)]
    [InlineData("calendarName", "\"Clients\\nContoso\"", NodeSettingsProblemCodes.LineBreak)]
    [InlineData("reminders", "\"sometimes\"", NodeSettingsProblemCodes.NotAllowed)]
    [InlineData("markerEnabled", "\"yes\"", NodeSettingsProblemCodes.WrongType)]
    [InlineData("markerDelayMinutes", "4", NodeSettingsProblemCodes.OutOfRange)]
    [InlineData("markerDelayMinutes", "1441", NodeSettingsProblemCodes.OutOfRange)]
    public void Validate_ActionSettingThatIsNotAllowed_NamesTheField(string setting, string json, string code)
    {
        // Arrange
        var settings = JsonNode.Parse(ActionSettings().GetRawText())!.AsObject();
        settings[setting] = JsonNode.Parse(json);

        // Act
        var problem = Assert.Single(Action.Validate(Parse(settings.ToJsonString())));

        // Assert
        Assert.Equal((setting, code), (problem.Field, problem.Code));
    }

    [Fact]
    public void SettingsSchema_Action_GivesTheChoicesAndTheMarkerRange()
    {
        // Act
        var properties = Action.SettingsSchema.GetProperty("properties");

        // Assert
        Assert.Equal(NodeKind.Action, Action.Kind);
        Assert.Equal("google", Action.ConnectionProvider);
        Assert.Equal(["none", "calendarDefault"], properties.GetProperty("reminders").GetProperty("enum").EnumerateArray().Select(value => value.GetString()));
        Assert.Equal((5, 1440, 30), (properties.GetProperty("markerDelayMinutes").GetProperty("minimum").GetInt32(), properties.GetProperty("markerDelayMinutes").GetProperty("maximum").GetInt32(), properties.GetProperty("markerDelayMinutes").GetProperty("default").GetInt32()));
        Assert.False(properties.GetProperty("calendarId").TryGetProperty("default", out _));
    }

    [Fact]
    public void Validate_NestedGroup_NamesTheFieldWithItsGroup()
    {
        // Arrange
        var declaration = new NodeSettingsDeclaration(null, [new GroupSetting("marks", "Marks", [new TextSetting("unanswered", "Unanswered", "[?]", 8, SingleLine: true)])]);

        // Act
        var tooLong = Assert.Single(declaration.Validate(Parse("""{ "marks": { "unanswered": "[unanswered]" } }""")));
        var missing = Assert.Single(declaration.Validate(Parse("""{ "marks": {} }""")));

        // Assert
        Assert.Equal(("marks.unanswered", NodeSettingsProblemCodes.OutOfRange), (tooLong.Field, tooLong.Code));
        Assert.Equal(("marks.unanswered", NodeSettingsProblemCodes.Required), (missing.Field, missing.Code));
        Assert.Equal("[?]", declaration.Defaults.GetProperty("marks").GetProperty("unanswered").GetString());
    }

    private static JsonElement TriggerSettings(string setting, int value)
    {
        var settings = JsonNode.Parse(Trigger.DefaultSettings.GetRawText())!.AsObject();
        settings[setting] = value;
        return Parse(settings.ToJsonString());
    }

    private static JsonElement ActionSettings()
    {
        var settings = JsonNode.Parse(Action.DefaultSettings.GetRawText())!.AsObject();
        settings["calendarId"] = "synthetic-calendar-1";
        settings["calendarName"] = "Clients";
        return Parse(settings.ToJsonString());
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

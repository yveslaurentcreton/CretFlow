using System.Text.Json;
using System.Text.Json.Nodes;
using CretFlow.Connectors.Flows;
using CretFlow.Connectors.Google.Flows;
using CretFlow.Connectors.Microsoft365.Flows;
using CretFlow.Connectors.Microsoft365.Graph;
using Microsoft.Extensions.Logging.Abstractions;

namespace CretFlow.Connectors.Tests.Flows;

// The settings of the connectors' node types: schema, defaults and validation from one declaration (REQ-015, REQ-016,
// REQ-019, REQ-020, REQ-078).
public sealed class NodeTypeSettingsTests
{
    private static readonly Microsoft365CalendarChangesNodeType Trigger = new(new GraphCalendarClient(new HttpClient(), new GraphMailboxGate(), NullLogger<GraphCalendarClient>.Instance));
    private static readonly GoogleCalendarMirrorNodeType Action = GoogleMirrorScriptedTests.Action(new ScriptedGoogleEvents());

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
    [InlineData("calendarName", "\"Clients\\u2028Contoso\"", NodeSettingsProblemCodes.LineBreak)]
    [InlineData("calendarName", "\"Clients\\u2029Contoso\"", NodeSettingsProblemCodes.LineBreak)]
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

    // The schema's pattern for a single-line text refuses what validation refuses, so the screen and the API agree.
    [Theory]
    [InlineData("Clients", true)]
    [InlineData("Clients\nContoso", false)]
    [InlineData("Clients\u0085Contoso", false)]
    [InlineData("Clients\u2028Contoso", false)]
    [InlineData("Clients\u2029Contoso", false)]
    public void SettingsSchema_SingleLinePattern_AgreesWithValidation(string text, bool isOneLine)
    {
        // Arrange
        var pattern = Action.SettingsSchema.GetProperty("properties").GetProperty("calendarName").GetProperty("pattern").GetString()!;
        var settings = JsonNode.Parse(ActionSettings().GetRawText())!.AsObject();
        settings["calendarName"] = text;

        // Act
        var matches = System.Text.RegularExpressions.Regex.IsMatch(text, pattern, System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));
        var problems = Action.Validate(Parse(settings.ToJsonString()));

        // Assert
        Assert.Equal(isOneLine, matches);
        Assert.Equal(isOneLine, problems.Count == 0);
    }

    // Length in Unicode code points, as JSON Schema's maxLength counts, and a blank text refused by both: the schema's
    // pattern and validation read every case the same way.
    [Theory]
    [InlineData("[?]", true)]
    [InlineData("a b", true)]
    [InlineData("(x)", true)]
    [InlineData("\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600", true)]
    [InlineData("\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600\U0001F600", false)]
    [InlineData("12345678", true)]
    [InlineData("123456789", false)]
    [InlineData("", false)]
    [InlineData(" ", false)]
    [InlineData("   ", false)]
    [InlineData("\u00a0", false)]
    [InlineData("\u3000", false)]
    [InlineData("\ufeff", false)]
    [InlineData("\u2003\u2009", false)]
    [InlineData("\t", false)]
    [InlineData("a\u0085", false)]
    public void SettingsSchema_TextLengthAndBlankText_AgreeWithValidation(string text, bool isAllowed)
    {
        // Arrange
        var declaration = new NodeSettingsDeclaration(null, [new TextSetting("mark", "Mark", "[?]", 8, SingleLine: true)]);
        var schema = declaration.Schema.GetProperty("properties").GetProperty("mark");
        var settings = new JsonObject { ["mark"] = text };

        // Act
        var schemaAllows = SchemaAllows(schema, text);
        var problems = declaration.Validate(Parse(settings.ToJsonString()));

        // Assert
        Assert.Equal(isAllowed, schemaAllows);
        Assert.Equal(isAllowed, problems.Count == 0);
    }

    [Theory]
    [InlineData("Line one\nline two", true)]
    [InlineData(" \n\t ", false)]
    [InlineData("", false)]
    public void SettingsSchema_BlankTextOfAMultiLineSetting_AgreesWithValidation(string text, bool isAllowed)
    {
        // Arrange
        var declaration = new NodeSettingsDeclaration(null, [new TextSetting("note", "Note", Default: null, 100, SingleLine: false)]);
        var schema = declaration.Schema.GetProperty("properties").GetProperty("note");
        var settings = new JsonObject { ["note"] = text };

        // Act
        var schemaAllows = SchemaAllows(schema, text);
        var problems = declaration.Validate(Parse(settings.ToJsonString()));

        // Assert
        Assert.Equal(isAllowed, schemaAllows);
        Assert.Equal(isAllowed, problems.Count == 0);
    }

    // The string keywords of a text setting's schema, as JSON Schema reads them: lengths in code points, the pattern
    // unanchored.
    private static bool SchemaAllows(JsonElement schema, string text)
    {
        var length = text.EnumerateRunes().Count();
        return length >= schema.GetProperty("minLength").GetInt32()
            && length <= schema.GetProperty("maxLength").GetInt32()
            && System.Text.RegularExpressions.Regex.IsMatch(text, schema.GetProperty("pattern").GetString()!, System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));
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

    // What validation lets through, the settings readers read: one rule decides both. A number is a whole number only
    // when it is written as one, as JsonElement.GetInt32 reads it; anything else is the wrong type or out of range.
    [Theory]
    [InlineData("7.0")]
    [InlineData("1e1")]
    [InlineData("7.00000000000000001")]
    [InlineData("2147483648")]
    [InlineData("-2147483649")]
    [InlineData("1e400")]
    [InlineData("-1e400")]
    [InlineData("\"7\"")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("[7]")]
    [InlineData("{}")]
    public void Validate_IntegerSettingNotWrittenAsAWholeNumberInRange_IsAProblemOfItsField(string json)
    {
        foreach (var (type, settings, setting, _) in IntegerSettingCases(json))
        {
            // Act
            var problem = Assert.Single(type.Validate(settings));

            // Assert
            Assert.Equal(setting, problem.Field);
            Assert.Contains(problem.Code, (string[])[NodeSettingsProblemCodes.WrongType, NodeSettingsProblemCodes.OutOfRange]);
        }
    }

    [Theory]
    [InlineData("7")]
    [InlineData("30")]
    [InlineData("90")]
    public void Validate_IntegerSettingWrittenAsAWholeNumberInRange_IsReadAsThatNumber(string json)
    {
        foreach (var (type, settings, _, read) in IntegerSettingCases(json))
        {
            // Act
            var problems = type.Validate(settings);

            // Assert
            Assert.Empty(problems);
            Assert.Equal(int.Parse(json, System.Globalization.CultureInfo.InvariantCulture), read(settings));
        }
    }

    // A lone surrogate, escaped in the JSON text, cannot become a .NET string: validation names the field instead of
    // throwing.
    [Theory]
    [InlineData("calendarName", "\"Clients \\ud800\"")]
    [InlineData("reminders", "\"\\udc00\"")]
    public void Validate_TextWithALoneSurrogate_IsAProblemOfItsField(string setting, string json)
    {
        // Arrange
        var settings = Parse($$"""{ "calendarId": "synthetic-calendar-1", "calendarName": "Clients", "reminders": "none", "markerEnabled": true, "markerDelayMinutes": 30, "{{setting}}": {{json}} }""");

        // Act
        var problems = Action.Validate(settings);

        // Assert
        Assert.Contains(problems, problem => problem.Field == setting && problem.Code != NodeSettingsProblemCodes.Duplicate);
    }

    [Fact]
    public void Validate_SettingNameWithALoneSurrogate_IsAnUnknownSetting()
    {
        // Arrange
        var settings = Parse("""{ "calendarId": "synthetic-calendar-1", "calendarName": "Clients", "reminders": "none", "markerEnabled": true, "markerDelayMinutes": 30, "colour\ud800": 1 }""");

        // Act
        var problem = Assert.Single(Action.Validate(settings));

        // Assert
        Assert.Equal(NodeSettingsProblemCodes.Unknown, problem.Code);
    }

    private static IEnumerable<(INodeType Type, JsonElement Settings, string Setting, Func<JsonElement, int> Read)> IntegerSettingCases(string json)
    {
        foreach (var (setting, read) in new (string, Func<Microsoft365CalendarChangesSettings, int>)[]
        {
            ("daysBack", settings => settings.DaysBack),
            ("daysAhead", settings => settings.DaysAhead),
            ("intervalMinutes", settings => settings.IntervalMinutes),
        })
        {
            var settings = JsonNode.Parse(Trigger.DefaultSettings.GetRawText())!.AsObject();
            settings[setting] = JsonNode.Parse(json);
            yield return (Trigger, Parse(settings.ToJsonString()), setting, value => read(Microsoft365CalendarChangesSettings.Read(value)));
        }

        var action = JsonNode.Parse(ActionSettings().GetRawText())!.AsObject();
        action["markerDelayMinutes"] = JsonNode.Parse(json);
        yield return (Action, Parse(action.ToJsonString()), "markerDelayMinutes", value => GoogleCalendarMirrorSettings.Read(value).MarkerDelayMinutes);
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

using System.Globalization;
using System.Text.Json;

namespace CretFlow.Connectors.Flows;

// The settings of a node type (or of a flow) declared once, from which its JSON Schema, its defaults and its
// validation follow, so the three cannot disagree.
public sealed class NodeSettingsDeclaration
{
    public const string SchemaDialect = "https://json-schema.org/draft/2020-12/schema";

    // The texts' rule, in the schema and in CheckText alike. White space is ECMAScript's \s (WhiteSpace and
    // LineTerminator), written out so that the schema's regular expressions and the server read the same set; the
    // controls are the C0 and C1 controls and the line and paragraph separators. A text has at least one character
    // that is not white space; a single-line text has no control.
    private const string WhiteSpaceClass = "\\t-\\r \\u00a0\\u1680\\u2000-\\u200a\\u2028\\u2029\\u202f\\u205f\\u3000\\ufeff";
    private const string ControlClass = "\\u0000-\\u001f\\u007f-\\u009f\\u2028\\u2029";
    private const string NotBlankPattern = "[^" + WhiteSpaceClass + "]";
    private const string SingleLinePattern = "^[^" + ControlClass + "]*[^" + ControlClass + WhiteSpaceClass + "][^" + ControlClass + "]*$";

    // The field of a setting whose name is not valid Unicode.
    private const string UnreadableName = "(unreadable name)";

    private readonly IReadOnlyList<NodeSetting> _settings;

    public NodeSettingsDeclaration(string? description, IReadOnlyList<NodeSetting> settings)
    {
        _settings = settings;
        Schema = Write(writer => WriteObjectSchema(writer, description, settings, isRoot: true));
        Defaults = Write(writer => WriteDefaults(writer, settings));
    }

    public JsonElement Schema { get; }

    // Settings without a default, such as a calendar chosen when a flow is created, are left out.
    public JsonElement Defaults { get; }

    public IReadOnlyList<NodeSettingsProblem> Validate(JsonElement settings)
    {
        var problems = new List<NodeSettingsProblem>();
        ValidateObject(settings, "", _settings, problems);
        return problems;
    }

    private static JsonElement Write(Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            write(writer);
        }

        using var document = JsonDocument.Parse(buffer.ToArray());
        return document.RootElement.Clone();
    }

    private static void WriteObjectSchema(Utf8JsonWriter writer, string? description, IReadOnlyList<NodeSetting> settings, bool isRoot)
    {
        writer.WriteStartObject();
        if (isRoot)
        {
            writer.WriteString("$schema", SchemaDialect);
        }

        writer.WriteString("type", "object");
        if (description is not null)
        {
            writer.WriteString("description", description);
        }

        writer.WriteStartObject("properties");
        foreach (var setting in settings)
        {
            writer.WritePropertyName(setting.Name);
            WriteSettingSchema(writer, setting);
        }

        writer.WriteEndObject();
        writer.WriteStartArray("required");
        foreach (var setting in settings)
        {
            writer.WriteStringValue(setting.Name);
        }

        writer.WriteEndArray();
        writer.WriteBoolean("additionalProperties", false);
        writer.WriteEndObject();
    }

    private static void WriteSettingSchema(Utf8JsonWriter writer, NodeSetting setting)
    {
        if (setting is GroupSetting group)
        {
            WriteObjectSchema(writer, group.Title, group.Settings, isRoot: false);
            return;
        }

        writer.WriteStartObject();
        writer.WriteString("title", setting.Title);
        switch (setting)
        {
            case IntegerSetting integer:
                writer.WriteString("type", "integer");
                writer.WriteNumber("minimum", integer.Minimum);
                writer.WriteNumber("maximum", integer.Maximum);
                writer.WriteNumber("default", integer.Default);
                break;
            case ChoiceSetting choice:
                writer.WriteString("type", "string");
                writer.WriteStartArray("enum");
                foreach (var value in choice.Values)
                {
                    writer.WriteStringValue(value);
                }

                writer.WriteEndArray();
                writer.WriteString("default", choice.Default);
                break;
            case TextSetting text:
                writer.WriteString("type", "string");
                writer.WriteNumber("minLength", 1);
                writer.WriteNumber("maxLength", text.MaximumLength);
                writer.WriteString("pattern", text.SingleLine ? SingleLinePattern : NotBlankPattern);

                if (text.Default is not null)
                {
                    writer.WriteString("default", text.Default);
                }

                break;
            case BooleanSetting boolean:
                writer.WriteString("type", "boolean");
                writer.WriteBoolean("default", boolean.Default);
                break;
            default:
                throw new System.Diagnostics.UnreachableException();
        }

        writer.WriteEndObject();
    }

    private static void WriteDefaults(Utf8JsonWriter writer, IReadOnlyList<NodeSetting> settings)
    {
        writer.WriteStartObject();
        foreach (var setting in settings)
        {
            switch (setting)
            {
                case IntegerSetting integer:
                    writer.WriteNumber(integer.Name, integer.Default);
                    break;
                case ChoiceSetting choice:
                    writer.WriteString(choice.Name, choice.Default);
                    break;
                case TextSetting { Default: { } value } text:
                    writer.WriteString(text.Name, value);
                    break;
                case TextSetting:
                    break;
                case BooleanSetting boolean:
                    writer.WriteBoolean(boolean.Name, boolean.Default);
                    break;
                case GroupSetting group:
                    writer.WritePropertyName(group.Name);
                    WriteDefaults(writer, group.Settings);
                    break;
                default:
                    throw new System.Diagnostics.UnreachableException();
            }
        }

        writer.WriteEndObject();
    }

    private static void ValidateObject(JsonElement value, string path, IReadOnlyList<NodeSetting> settings, List<NodeSettingsProblem> problems)
    {
        if (value.ValueKind is not JsonValueKind.Object)
        {
            problems.Add(new(path, NodeSettingsProblemCodes.NotAnObject, $"{Describe(path, "The settings")} must be an object."));
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            // A name with a lone surrogate cannot become a string, and is no setting's name.
            var name = TryGetName(property) ?? UnreadableName;
            var field = Join(path, name);
            if (!seen.Add(name))
            {
                problems.Add(new(field, NodeSettingsProblemCodes.Duplicate, $"{field} is given more than once."));
            }
            else if (!settings.Any(setting => setting.Name == name))
            {
                problems.Add(new(field, NodeSettingsProblemCodes.Unknown, $"{field} is not a setting of this node."));
            }
        }

        foreach (var setting in settings)
        {
            var field = Join(path, setting.Name);
            if (!value.TryGetProperty(setting.Name, out var settingValue))
            {
                problems.Add(new(field, NodeSettingsProblemCodes.Required, $"{field} is required."));
                continue;
            }

            if (setting is GroupSetting group)
            {
                ValidateObject(settingValue, field, group.Settings, problems);
            }
            else if (CheckValue(setting, field, settingValue) is { } problem)
            {
                problems.Add(problem);
            }
        }
    }

    private static NodeSettingsProblem? CheckValue(NodeSetting setting, string field, JsonElement value) => setting switch
    {
        IntegerSetting integer => CheckInteger(integer, field, value),
        ChoiceSetting choice => TryGetText(value) is { } chosen && choice.Values.Contains(chosen)
            ? null
            : new(field, NodeSettingsProblemCodes.NotAllowed, $"{field} is one of {string.Join(", ", choice.Values)}."),
        TextSetting text => CheckText(text, field, value),
        BooleanSetting => value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? null
            : new(field, NodeSettingsProblemCodes.WrongType, $"{field} is true or false."),
        _ => throw new System.Diagnostics.UnreachableException(),
    };

    private static NodeSettingsProblem? CheckInteger(IntegerSetting setting, string field, JsonElement value)
    {
        var range = string.Create(CultureInfo.InvariantCulture, $"{setting.Minimum} to {setting.Maximum}");
        // The readers take the value with JsonElement.GetInt32, so the same rule decides here: a whole number written
        // without a fraction or an exponent, inside the range of int. 7.0 and 1e1 are the wrong type.
        if (value.ValueKind is not JsonValueKind.Number || !value.TryGetInt32(out var number))
        {
            return new(field, NodeSettingsProblemCodes.WrongType, $"{field} is a whole number from {range}.");
        }

        return number < setting.Minimum || number > setting.Maximum
            ? new(field, NodeSettingsProblemCodes.OutOfRange, $"{field} is from {range}.")
            : null;
    }

    private static NodeSettingsProblem? CheckText(TextSetting setting, string field, JsonElement value)
    {
        if (TryGetText(value) is not { } text)
        {
            return new(field, NodeSettingsProblemCodes.WrongType, $"{field} is a text.");
        }

        // Lengths in Unicode code points, as the schema's maxLength counts them.
        if (text.All(IsWhiteSpace) || text.EnumerateRunes().Count() > setting.MaximumLength)
        {
            return new(field, NodeSettingsProblemCodes.OutOfRange, string.Create(CultureInfo.InvariantCulture, $"{field} has 1 to {setting.MaximumLength} characters."));
        }

        return setting.SingleLine && text.Any(IsLineBreakOrControl)
            ? new(field, NodeSettingsProblemCodes.LineBreak, $"{field} is one line, without line breaks or control characters.")
            : null;
    }

    // ControlClass: the control characters, which include the line feed, the carriage return and the next line, and
    // the line and paragraph separators.
    private static bool IsLineBreakOrControl(char character) => char.IsControl(character) || character is '\u2028' or '\u2029';

    // WhiteSpaceClass.
    private static bool IsWhiteSpace(char character) =>
        character is (>= '\t' and <= '\r') or ' ' or '\u00a0' or '\u1680' or (>= '\u2000' and <= '\u200a') or '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff';

    // A JSON string can escape a lone surrogate, which no .NET string can hold: such a text is not a text, and the
    // readers' GetString would throw on it.
    private static string? TryGetText(JsonElement value)
    {
        if (value.ValueKind is not JsonValueKind.String)
        {
            return null;
        }

        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static string? TryGetName(JsonProperty property)
    {
        try
        {
            return property.Name;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static string Join(string path, string name) => path.Length == 0 ? name : $"{path}.{name}";

    private static string Describe(string path, string root) => path.Length == 0 ? root : path;
}

// Name is the property in the settings object; Title is the label of the schema.
public abstract record NodeSetting(string Name, string Title);

public sealed record IntegerSetting(string Name, string Title, int Default, int Minimum, int Maximum) : NodeSetting(Name, Title);

public sealed record ChoiceSetting(string Name, string Title, string Default, IReadOnlyList<string> Values) : NodeSetting(Name, Title);

// 1 to MaximumLength Unicode code points, at least one of them not white space; a single-line text has no control
// characters and no line or paragraph separator. Default null means the setting has no default and must be given.
public sealed record TextSetting(string Name, string Title, string? Default, int MaximumLength, bool SingleLine) : NodeSetting(Name, Title);

public sealed record BooleanSetting(string Name, string Title, bool Default) : NodeSetting(Name, Title);

public sealed record GroupSetting(string Name, string Title, IReadOnlyList<NodeSetting> Settings) : NodeSetting(Name, Title);

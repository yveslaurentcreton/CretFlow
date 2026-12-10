using System.Text.Json;

namespace CretFlow.Connectors.Flows;

// A type of node in the catalogue: what a flow definition names in a node's "type", with the settings it takes. The
// run behaviour is added to the same class through ITriggerNode, IProcessorNode or IActionNode, which extend this.
public interface INodeType
{
    // Such as "microsoft365.calendar.changes"; unique in the catalogue.
    string Key { get; }

    NodeKind Kind { get; }

    // The ProviderKeys value of the connection a node of this type needs, or null for a type without a connection.
    string? ConnectionProvider { get; }

    // A JSON Schema document (draft 2020-12) of the settings object, served to the UI.
    JsonElement SettingsSchema { get; }

    // A settings object that passes Validate, except for settings without a default.
    JsonElement DefaultSettings { get; }

    // One problem per issue; empty when the settings are valid.
    IReadOnlyList<NodeSettingsProblem> Validate(JsonElement settings);
}

// Field is the path inside the settings object, such as "daysAhead" or "marks.unanswered"; empty for the object itself.
public sealed record NodeSettingsProblem(string Field, string Code, string Message);

public static class NodeSettingsProblemCodes
{
    public const string NotAnObject = "notAnObject";
    public const string Required = "required";
    public const string Unknown = "unknown";
    public const string Duplicate = "duplicate";
    public const string WrongType = "wrongType";
    public const string OutOfRange = "outOfRange";
    public const string NotAllowed = "notAllowed";
    public const string LineBreak = "lineBreak";
}

using System.Text.Json;

namespace CretFlow.Api.Flows;

// FlowSettings declares the settings of the flow as a whole (the mass-deletion guard), beside its nodes'.
internal sealed record ListNodeTypesResponse(IReadOnlyList<ListNodeTypesResponse.NodeType> NodeTypes, ListNodeTypesResponse.Settings FlowSettings)
{
    public sealed record NodeType(string Key, string Kind, string? ConnectionProvider, JsonElement SettingsSchema, JsonElement DefaultSettings);

    public sealed record Settings(JsonElement SettingsSchema, JsonElement DefaultSettings);
}

// Version is the definition's version, the one a save gives as expectedVersion.
internal sealed record GetFlowResponse
{
    public required Guid Id { get; init; }

    public required string Name { get; init; }

    public required string State { get; init; }

    public string? PauseReason { get; init; }

    public DateTime? PausedAt { get; init; }

    public required long Version { get; init; }

    public required JsonElement Definition { get; init; }

    public required DateTime DefinitionSavedAt { get; init; }

    public required DateTime CreatedAt { get; init; }

    public DateTime? LastRunAt { get; init; }

    public DateTime? LastSuccessAt { get; init; }

    public DateTime? NextDueAt { get; init; }

    public DateTime? LastRebaselineAt { get; init; }

    public DateTime? NextRebaselineAt { get; init; }
}

internal sealed record SaveFlowDefinitionResponse(long Version);

// Newest first; NextBefore is the value of "before" for the next page, null on the last.
internal sealed record ListFlowVersionsResponse(IReadOnlyList<ListFlowVersionsResponse.Item> Versions, long? NextBefore)
{
    public sealed record Item(long Version, DateTime SavedAt, JsonElement Definition);
}

namespace CretFlow.Api.Data;

internal sealed record DatabaseState(
    bool Exists,
    bool HasMigrationLock,
    IReadOnlyList<string> PendingMigrations,
    IReadOnlyList<string> UnknownMigrations);

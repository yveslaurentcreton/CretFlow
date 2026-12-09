namespace CretFlow.Api.Connections;

// Each endpoint has a response type of its own. None carries a secret, a refresh token or anything derived from them:
// only whether a secret is set and its expiry date.
internal sealed record ListConnectionsResponse(IReadOnlyList<ListConnectionsResponse.Connection> Connections)
{
    internal sealed record Connection
    {
        public required Guid Id { get; init; }

        public required string Provider { get; init; }

        public required string Label { get; init; }

        public required Settings ProviderSettings { get; init; }

        public required string? AccountName { get; init; }

        public required string State { get; init; }

        public required string? Reason { get; init; }

        public required string? ProviderCode { get; init; }

        public required bool SecretSet { get; init; }

        public required DateOnly? SecretExpiresOn { get; init; }

        public required IReadOnlyList<string> GrantedScopes { get; init; }

        public required IReadOnlyList<string> RequiredScopes { get; init; }

        public required DateTime? ConsentedAt { get; init; }

        public required DateTime? LastRefreshAt { get; init; }

        public required DateTime? GrantExpiresAt { get; init; }

        public required string? TargetCalendarId { get; init; }

        public required string? TargetCalendarName { get; init; }
    }

    internal sealed record Settings(string ClientId, string? TenantId, string? Shape, string? CalendarAccess, string RedirectChoice);
}

internal sealed record GetConnectionResponse
{
    public required Guid Id { get; init; }

    public required string Provider { get; init; }

    public required string Label { get; init; }

    public required Settings ProviderSettings { get; init; }

    public required string? AccountName { get; init; }

    public required string State { get; init; }

    public required string? Reason { get; init; }

    public required string? ProviderCode { get; init; }

    public required bool SecretSet { get; init; }

    public required DateOnly? SecretExpiresOn { get; init; }

    public required IReadOnlyList<string> GrantedScopes { get; init; }

    public required IReadOnlyList<string> RequiredScopes { get; init; }

    public required DateTime? ConsentedAt { get; init; }

    public required DateTime? LastRefreshAt { get; init; }

    public required DateTime? GrantExpiresAt { get; init; }

    public required string? TargetCalendarId { get; init; }

    public required string? TargetCalendarName { get; init; }

    internal sealed record Settings(string ClientId, string? TenantId, string? Shape, string? CalendarAccess, string RedirectChoice);
}

internal sealed record CreateConnectionResponse
{
    public required Guid Id { get; init; }

    public required string Provider { get; init; }

    public required string Label { get; init; }

    public required Settings ProviderSettings { get; init; }

    public required string? AccountName { get; init; }

    public required string State { get; init; }

    public required string? Reason { get; init; }

    public required string? ProviderCode { get; init; }

    public required bool SecretSet { get; init; }

    public required DateOnly? SecretExpiresOn { get; init; }

    public required IReadOnlyList<string> GrantedScopes { get; init; }

    public required IReadOnlyList<string> RequiredScopes { get; init; }

    public required DateTime? ConsentedAt { get; init; }

    public required DateTime? LastRefreshAt { get; init; }

    public required DateTime? GrantExpiresAt { get; init; }

    public required string? TargetCalendarId { get; init; }

    public required string? TargetCalendarName { get; init; }

    internal sealed record Settings(string ClientId, string? TenantId, string? Shape, string? CalendarAccess, string RedirectChoice);
}

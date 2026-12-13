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

        // secretExpiresSoon or secretExpired by today's UTC date (REQ-012), else null.
        public required string? Warning { get; init; }

        // unknown for a secret that can have an expiry date but has none, else null. Named secretExpiry in the API.
        [System.Text.Json.Serialization.JsonPropertyName("secretExpiry")]
        public required string? ExpiryDateStatus { get; init; }

        public required IReadOnlyList<string> GrantedScopes { get; init; }

        public required IReadOnlyList<string> RequiredScopes { get; init; }

        public required DateTime? ConsentedAt { get; init; }

        public required DateTime? LastRefreshAt { get; init; }

        public required DateTime? GrantExpiresAt { get; init; }

        public required string? TargetCalendarId { get; init; }

        public required string? TargetCalendarName { get; init; }

        // The flows that use the connection; one in use is not removed.
        public required IReadOnlyList<ConnectionUserResponse> UsedBy { get; init; }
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

    // secretExpiresSoon or secretExpired by today's UTC date (REQ-012), else null.
    public required string? Warning { get; init; }

    // unknown for a secret that can have an expiry date but has none, else null. Named secretExpiry in the API.
    [System.Text.Json.Serialization.JsonPropertyName("secretExpiry")]
    public required string? ExpiryDateStatus { get; init; }

    public required IReadOnlyList<string> GrantedScopes { get; init; }

    public required IReadOnlyList<string> RequiredScopes { get; init; }

    public required DateTime? ConsentedAt { get; init; }

    public required DateTime? LastRefreshAt { get; init; }

    public required DateTime? GrantExpiresAt { get; init; }

    public required string? TargetCalendarId { get; init; }

    public required string? TargetCalendarName { get; init; }

    // The flows that use the connection; one in use is not removed.
    public required IReadOnlyList<ConnectionUserResponse> UsedBy { get; init; }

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

    // secretExpiresSoon or secretExpired by today's UTC date (REQ-012), else null.
    public required string? Warning { get; init; }

    // unknown for a secret that can have an expiry date but has none, else null. Named secretExpiry in the API.
    [System.Text.Json.Serialization.JsonPropertyName("secretExpiry")]
    public required string? ExpiryDateStatus { get; init; }

    public required IReadOnlyList<string> GrantedScopes { get; init; }

    public required IReadOnlyList<string> RequiredScopes { get; init; }

    public required DateTime? ConsentedAt { get; init; }

    public required DateTime? LastRefreshAt { get; init; }

    public required DateTime? GrantExpiresAt { get; init; }

    public required string? TargetCalendarId { get; init; }

    public required string? TargetCalendarName { get; init; }

    // The flows that use the connection; one in use is not removed.
    public required IReadOnlyList<ConnectionUserResponse> UsedBy { get; init; }

    internal sealed record Settings(string ClientId, string? TenantId, string? Shape, string? CalendarAccess, string RedirectChoice);
}

internal sealed record ConnectionUserResponse(Guid Id, string Name);

// The setup facts of a Microsoft 365 registration: per shape the platform to choose, the redirect URI to register,
// how the sign-in completes and whether the shape works with CretFlow's public URL; and the permissions to grant.
internal sealed record Microsoft365SetupResponse(IReadOnlyList<Microsoft365SetupResponse.Shape> Shapes, IReadOnlyList<Microsoft365SetupResponse.Permission> Permissions)
{
    internal sealed record Shape(string Name, string Platform, string RedirectUri, string Completion, bool Allowed, string? NotAllowedReason);

    internal sealed record Permission(string Name, string Meaning);
}

// The setup facts of a Google OAuth client: the application type to create, per redirect the URI to register, how the
// sign-in completes and whether Google accepts it with CretFlow's public URL, and per calendar access the scopes to
// add on the consent screen.
internal sealed record GoogleSetupResponse(
    string ClientType,
    IReadOnlyList<GoogleSetupResponse.Redirect> Redirects,
    IReadOnlyList<GoogleSetupResponse.CalendarAccess> CalendarAccesses)
{
    internal sealed record Redirect(string Name, string RedirectUri, string Completion, bool Allowed, string? NotAllowedReason);

    internal sealed record CalendarAccess(string Name, IReadOnlyList<Permission> Permissions);

    internal sealed record Permission(string Scope, string Name, string Meaning);
}

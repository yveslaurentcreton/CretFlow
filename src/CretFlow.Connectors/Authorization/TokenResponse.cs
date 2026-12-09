namespace CretFlow.Connectors.Authorization;

// The successful answer of a token endpoint. A class, not a record: a record's generated ToString would print the
// tokens into any log line or exception message that formats it.
public sealed class TokenResponse
{
    public required string AccessToken { get; init; }

    public string? TokenType { get; init; }

    public TimeSpan? ExpiresIn { get; init; }

    public string? RefreshToken { get; init; }

    // The space-separated scope value as the provider returned it; null when the response has none.
    public string? Scope { get; init; }

    public string? IdToken { get; init; }

    public TimeSpan? RefreshTokenExpiresIn { get; init; }
}

public enum TokenResponseKind
{
    Redemption,
    Refresh,
}

public sealed record TokenResponseContext(TokenResponseKind Kind, IReadOnlyList<string> RequestedScopes, TokenResponse Response);

// Key is the stable identity of the account at the provider; Name is what the owner reads.
public sealed record AuthorizedAccount(string Key, string Name);

public abstract record TokenResponseReading
{
    private TokenResponseReading()
    {
    }

    // GrantedScopes null: the granted scopes stay as they are. Account is set for a redemption.
    // GrantLifetime is set when the provider limits how long the grant lasts.
    public sealed record Accepted(IReadOnlySet<string>? GrantedScopes, AuthorizedAccount? Account, TimeSpan? GrantLifetime) : TokenResponseReading;

    public sealed record PermissionMissing(string Permission) : TokenResponseReading;

    public sealed record RefreshTokenMissing : TokenResponseReading;

    // Detail names what does not match, for example the tenant that answered; never a token.
    public sealed record AccountRejected(string Detail) : TokenResponseReading;
}

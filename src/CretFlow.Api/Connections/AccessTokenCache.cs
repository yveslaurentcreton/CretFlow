using System.Collections.Concurrent;

namespace CretFlow.Api.Connections;

// Access tokens are held in memory only, per connection, and never stored.
internal sealed class AccessTokenCache
{
    private readonly ConcurrentDictionary<Guid, CachedAccessToken> _tokens = new();

    public CachedAccessToken? Find(Guid connectionId) => _tokens.GetValueOrDefault(connectionId);

    public void Remember(Guid connectionId, CachedAccessToken token) => _tokens[connectionId] = token;

    public void Forget(Guid connectionId) => _tokens.TryRemove(connectionId, out _);
}

internal sealed record CachedAccessToken(string AccessToken, DateTimeOffset ExpiresAt)
{
    // A token response without expires_in is taken to last an hour.
    public static readonly TimeSpan AssumedLifetime = TimeSpan.FromHours(1);

    public static CachedAccessToken From(Connectors.Authorization.TokenResponse response, DateTimeOffset now) =>
        new(response.AccessToken, now + (response.ExpiresIn ?? AssumedLifetime));

    public override string ToString() => $"{nameof(CachedAccessToken)} {{ {nameof(ExpiresAt)} = {ExpiresAt:O} }}";
}

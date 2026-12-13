namespace CretFlow.Api.Connections;

// Access tokens are held in memory only, per connection, and never stored. Each token is remembered with the version of
// the connection that its save produced, and a token of a lower version than the one held is dropped, so the cache keeps
// the newest. When a connection is set aside for re-authorization its token is revoked: it goes at once, and a token of
// an earlier version that a writer still holds is not remembered afterwards.
internal sealed class AccessTokenCache
{
    private readonly Dictionary<Guid, (CachedAccessToken Token, long ConnectionVersion)> _tokens = [];
    private readonly Dictionary<Guid, long> _revokedBelow = [];
    private readonly Lock _lock = new();

    public CachedAccessToken? Find(Guid connectionId)
    {
        lock (_lock)
        {
            return _tokens.TryGetValue(connectionId, out var cached) ? cached.Token : null;
        }
    }

    public void Remember(Guid connectionId, CachedAccessToken token, long connectionVersion)
    {
        lock (_lock)
        {
            if (_revokedBelow.TryGetValue(connectionId, out var lowestVersion) && connectionVersion < lowestVersion)
            {
                return;
            }

            if (_tokens.TryGetValue(connectionId, out var cached) && connectionVersion < cached.ConnectionVersion)
            {
                return;
            }

            _tokens[connectionId] = (token, connectionVersion);
        }
    }

    public void Forget(Guid connectionId)
    {
        lock (_lock)
        {
            _tokens.Remove(connectionId);
        }
    }

    // Drops the token only when it is the one given, so a newer token another caller got meanwhile stays.
    public void Forget(Guid connectionId, string accessToken)
    {
        lock (_lock)
        {
            if (_tokens.TryGetValue(connectionId, out var cached) && string.Equals(cached.Token.AccessToken, accessToken, StringComparison.Ordinal))
            {
                _tokens.Remove(connectionId);
            }
        }
    }

    // The connection's version after the save that set it aside.
    public void Revoke(Guid connectionId, long connectionVersion)
    {
        lock (_lock)
        {
            _tokens.Remove(connectionId);
            _revokedBelow[connectionId] = Math.Max(connectionVersion, _revokedBelow.GetValueOrDefault(connectionId));
        }
    }
}

internal sealed record CachedAccessToken(string AccessToken, DateTimeOffset ExpiresAt)
{
    // A token response without expires_in is taken to last an hour.
    public static readonly TimeSpan AssumedLifetime = TimeSpan.FromHours(1);

    public static CachedAccessToken From(Connectors.Authorization.TokenResponse response, DateTimeOffset now) =>
        new(response.AccessToken, now + (response.ExpiresIn ?? AssumedLifetime));

    public override string ToString() => $"{nameof(CachedAccessToken)} {{ {nameof(ExpiresAt)} = {ExpiresAt:O} }}";
}

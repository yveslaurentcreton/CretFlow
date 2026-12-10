namespace CretFlow.Api.Connections;

// Access tokens are held in memory only, per connection, and never stored. Each token is remembered with the version of
// the connection that its save produced. When a connection is set aside for re-authorization its token is revoked: it
// goes at once, and a token of an earlier version that a writer still holds is not remembered afterwards.
internal sealed class AccessTokenCache
{
    private readonly Dictionary<Guid, CachedAccessToken> _tokens = [];
    private readonly Dictionary<Guid, long> _revokedBelow = [];
    private readonly Lock _lock = new();

    public CachedAccessToken? Find(Guid connectionId)
    {
        lock (_lock)
        {
            return _tokens.GetValueOrDefault(connectionId);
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

            _tokens[connectionId] = token;
        }
    }

    public void Forget(Guid connectionId)
    {
        lock (_lock)
        {
            _tokens.Remove(connectionId);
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

using CretFlow.Connectors.Authorization;

namespace CretFlow.Api.Connections;

// Hands out access tokens for connections. A token is used while more than five minutes of it remain; then one
// refresh per connection runs, and every caller that asks meanwhile waits for that same refresh.
internal sealed partial class ConnectionAccessTokenSource(
    IServiceScopeFactory scopes,
    AccessTokenCache accessTokens,
    TimeProvider timeProvider,
    IHostApplicationLifetime lifetime,
    ILogger<ConnectionAccessTokenSource> logger) : IAccessTokenSource
{
    public static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopes = scopes;
    private readonly AccessTokenCache _accessTokens = accessTokens;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly IHostApplicationLifetime _lifetime = lifetime;
    private readonly ILogger<ConnectionAccessTokenSource> _logger = logger;
    private readonly Dictionary<Guid, Task<AccessTokenResult>> _refreshes = [];
    private readonly Lock _refreshesLock = new();

    public Task<AccessTokenResult> GetAccessTokenAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        if (FreshToken(connectionId) is { } issued)
        {
            return Task.FromResult<AccessTokenResult>(issued);
        }

        Task<AccessTokenResult> refresh;
        lock (_refreshesLock)
        {
            if (!_refreshes.TryGetValue(connectionId, out refresh!))
            {
                refresh = RefreshAsync(connectionId);
                _refreshes[connectionId] = refresh;
            }
        }

        // A caller that gives up does not cancel the refresh the others wait for.
        return refresh.WaitAsync(cancellationToken);
    }

    public Task<AccessTokenResult> GetFreshAccessTokenAsync(Guid connectionId, string refusedAccessToken, CancellationToken cancellationToken)
    {
        _accessTokens.Forget(connectionId, refusedAccessToken);
        return GetAccessTokenAsync(connectionId, cancellationToken);
    }

    private AccessTokenResult.Issued? FreshToken(Guid connectionId) =>
        _accessTokens.Find(connectionId) is { } cached && cached.ExpiresAt - _timeProvider.GetUtcNow() > RefreshMargin
            ? new AccessTokenResult.Issued(cached.AccessToken, cached.ExpiresAt)
            : null;

    private async Task<AccessTokenResult> RefreshAsync(Guid connectionId)
    {
        // Leaves the lock of the caller before any work.
        await Task.Yield();
        try
        {
            if (FreshToken(connectionId) is { } issued)
            {
                return issued;
            }

            await using var scope = _scopes.CreateAsyncScope();
            var outcome = await scope.ServiceProvider.GetRequiredService<RefreshAccessToken>().ExecuteAsync(connectionId, _lifetime.ApplicationStopping);
            return Result(connectionId, outcome);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !_lifetime.ApplicationStopping.IsCancellationRequested)
        {
            // Only the type: an exception's message is not guaranteed to leave credentials out.
            LogRefreshFailed(_logger, connectionId, exception.GetType().FullName);
            return new AccessTokenResult.TemporarilyUnavailable();
        }
        finally
        {
            lock (_refreshesLock)
            {
                _refreshes.Remove(connectionId);
            }
        }
    }

    private AccessTokenResult Result(Guid connectionId, TokenRefreshOutcome outcome)
    {
        switch (outcome)
        {
            case TokenRefreshOutcome.Refreshed refreshed:
                _accessTokens.Remember(connectionId, refreshed.Token, refreshed.ConnectionVersion);
                return new AccessTokenResult.Issued(refreshed.Token.AccessToken, refreshed.Token.ExpiresAt);
            case TokenRefreshOutcome.NotConnected:
                _accessTokens.Forget(connectionId);
                return new AccessTokenResult.NotConnected();
            case TokenRefreshOutcome.ReauthorizationRequired required:
                _accessTokens.Forget(connectionId);
                return new AccessTokenResult.ReauthorizationRequired(required.Reason);
            case TokenRefreshOutcome.PermanentFailure failure:
                _accessTokens.Forget(connectionId);
                return new AccessTokenResult.ReauthorizationRequired(failure.Reason);
            case TokenRefreshOutcome.TemporarilyUnavailable unavailable:
                LogTemporarilyUnavailable(_logger, connectionId, unavailable.Cause);
                return new AccessTokenResult.TemporarilyUnavailable();
            default:
                throw new System.Diagnostics.UnreachableException();
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The refresh of connection {ConnectionId} failed with {ExceptionType}; the connection is unchanged and a later request tries again")]
    private static partial void LogRefreshFailed(ILogger logger, Guid connectionId, string? exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No access token for connection {ConnectionId} for now: {Cause}; the connection is unchanged")]
    private static partial void LogTemporarilyUnavailable(ILogger logger, Guid connectionId, string cause);
}

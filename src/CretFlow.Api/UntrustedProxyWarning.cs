using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

namespace CretFlow.Api;

// Forwarded headers from a peer that CRETFLOW_TRUSTED_PROXIES does not list are ignored, so behind such a proxy every
// client shares the proxy's address and its sign-in limits. One warning per start says so and names the setting.
internal sealed partial class UntrustedProxyWarning(IOptions<ForwardedHeadersOptions> options, ILogger<UntrustedProxyWarning> logger)
{
    private readonly ForwardedHeadersOptions _options = options.Value;
    private readonly ILogger<UntrustedProxyWarning> _logger = logger;
    private int _warned;

    public void Inspect(HttpContext context)
    {
        if (Volatile.Read(ref _warned) == 1 || !CarriesForwardedHeaders(context.Request.Headers) || IsTrusted(context.Connection.RemoteIpAddress))
        {
            return;
        }

        if (Interlocked.Exchange(ref _warned, 1) == 0)
        {
            LogUntrustedProxy(_logger);
        }
    }

    private bool CarriesForwardedHeaders(IHeaderDictionary headers) =>
        headers.ContainsKey(_options.ForwardedForHeaderName) || headers.ContainsKey(_options.ForwardedProtoHeaderName);

    // As the forwarded-headers middleware decides it, also for an IPv4 address that arrives mapped to IPv6.
    private bool IsTrusted(IPAddress? peer)
    {
        if (peer is null)
        {
            return false;
        }

        IPAddress[] candidates = peer.IsIPv4MappedToIPv6 ? [peer, peer.MapToIPv4()] : [peer];
        return candidates.Any(address => _options.KnownProxies.Contains(address) || _options.KnownIPNetworks.Any(network => network.Contains(address)));
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "A request carried X-Forwarded-For or X-Forwarded-Proto from a peer that is not in CRETFLOW_TRUSTED_PROXIES. CretFlow ignores these headers, so the sign-in limits apply to the proxy's address and count all clients behind it together. Behind a reverse proxy or a tunnel, set CRETFLOW_TRUSTED_PROXIES to its address or network.")]
    private static partial void LogUntrustedProxy(ILogger logger);
}

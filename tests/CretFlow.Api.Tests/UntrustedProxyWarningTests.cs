using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CretFlow.Api.Tests;

// Behind a proxy that CRETFLOW_TRUSTED_PROXIES does not list, every client shares one sign-in bucket. The owner learns
// it from one warning per start.
public sealed class UntrustedProxyWarningTests : IDisposable
{
    private const string Proxy = "192.0.2.1";
    private const string Client = "198.51.100.1";

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Theory]
    [InlineData("X-Forwarded-For", Client)]
    [InlineData("X-Forwarded-Proto", "https")]
    public async Task Request_ForwardedHeaderFromUntrustedPeer_WarnsOncePerStartNamingTheSetting(string header, string value)
    {
        // Arrange
        using var application = FromPeer(new CretFlowApplication(_directory), Proxy);
        using var client = application.CreateClient();

        // Act
        await SendAsync(client, header, value);
        await SendAsync(client, header, value);

        // Assert
        var warning = Assert.Single(Warnings(application));
        Assert.Contains("CRETFLOW_TRUSTED_PROXIES", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Proxy, warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Proxy, Proxy)]
    [InlineData("127.0.0.2", "127.0.0.0/8")]
    public async Task Request_ForwardedHeaderFromTrustedPeer_DoesNotWarn(string peer, string trustedProxies)
    {
        // Arrange
        using var application = FromPeer(new CretFlowApplication(_directory).WithSetting("CRETFLOW_TRUSTED_PROXIES", trustedProxies), peer);
        using var client = application.CreateClient();

        // Act
        await SendAsync(client, "X-Forwarded-For", Client);

        // Assert
        Assert.Empty(Warnings(application));
    }

    [Fact]
    public async Task Request_ForwardedHeaderFromTrustedPeerMappedToIPv6_DoesNotWarn()
    {
        // Arrange
        using var application = FromPeer(new CretFlowApplication(_directory).WithSetting("CRETFLOW_TRUSTED_PROXIES", Proxy), "::ffff:" + Proxy);
        using var client = application.CreateClient();

        // Act
        await SendAsync(client, "X-Forwarded-For", Client);

        // Assert
        Assert.Empty(Warnings(application));
    }

    [Fact]
    public async Task Request_WithoutForwardedHeaders_DoesNotWarn()
    {
        // Arrange
        using var application = FromPeer(new CretFlowApplication(_directory), Proxy);
        using var client = application.CreateClient();

        // Act
        using var response = await client.GetAsync(new Uri("/healthz", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(Warnings(application));
    }

    // The in-memory server has no peer address; this sets one before CretFlow's pipeline runs.
    private static CretFlowApplication FromPeer(CretFlowApplication application, string peer) =>
        application.WithServices(services => services.AddSingleton<IStartupFilter>(new PeerAddress(IPAddress.Parse(peer))));

    private static async Task SendAsync(HttpClient client, string header, string value)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/healthz", UriKind.Relative));
        request.Headers.Add(header, value);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static List<CapturedLog> Warnings(CretFlowApplication application) =>
        application.Logs.Entries.Where(entry => entry.Category == "CretFlow.Api.UntrustedProxyWarning" && entry.Level == LogLevel.Warning).ToList();

    private sealed class PeerAddress(IPAddress address) : IStartupFilter
    {
        private readonly IPAddress _address = address;

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = _address;
                return nextMiddleware(context);
            });
            next(app);
        };
    }
}

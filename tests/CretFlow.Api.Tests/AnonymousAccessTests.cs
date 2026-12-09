using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CretFlow.Api.Tests;

// Everything requires the signed-in owner, except what this list names. An endpoint that allows anonymous access
// without being on it fails the first test.
public sealed class AnonymousAccessTests : IDisposable
{
    private const string AnyMethod = "*";

    private static readonly HashSet<string> AnonymousEndpoints =
    [
        "* /healthz",
        "* /readyz",
        // The session check answers 401 itself and hands out the anti-forgery token for the sign-in.
        "GET /api/session",
        "POST /api/session",
        // First start only: both answer 404 once the owner exists.
        "GET /api/setup",
        "POST /api/setup",
        // The page itself, which shows the sign-in screen without a session; a missing file answers 404.
        "GET {*path:nonfile}",
        "HEAD {*path:nonfile}",
        "* {*path:file}",
        // The OAuth redirect: without the owner's session it looks nothing up and sends the browser to sign in.
        "GET /oauth/callback",
        "GET /cretflow/oauth/callback",
    ];

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void Endpoints_AllowingAnonymousAccess_AreAllOnTheList()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);

        // Act
        var anonymous = Endpoints(application)
            .Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Where(endpoint => !IsStaticAsset(endpoint))
            .SelectMany(Describe)
            .ToList();

        // Assert
        Assert.All(anonymous, endpoint => Assert.Contains(endpoint, AnonymousEndpoints));
    }

    [Fact]
    public void Authorization_EndpointWithoutItsOwnRule_RequiresAnAuthenticatedOwner()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);

        // Act
        var fallback = application.Services.GetRequiredService<IOptions<AuthorizationOptions>>().Value.FallbackPolicy;

        // Assert
        Assert.NotNull(fallback);
        Assert.Contains(fallback.Requirements, requirement => requirement is Microsoft.AspNetCore.Authorization.Infrastructure.DenyAnonymousAuthorizationRequirement);
    }

    [Fact]
    public async Task Send_EveryProtectedApiEndpointWithoutSession_ReturnsUnauthorizedWithoutData()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var client = application.CreateClient();
        var protectedEndpoints = Endpoints(application)
            .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith("/api", StringComparison.Ordinal) == true)
            .Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null)
            .SelectMany(endpoint => Methods(endpoint).Select(method => (Method: method, Path: SamplePath(endpoint))))
            .ToList();
        Assert.NotEmpty(protectedEndpoints);

        foreach (var (method, path) in protectedEndpoints)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method == AnyMethod ? "GET" : method), new Uri(path, UriKind.Relative));

            // Act
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            // Assert
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{method} {path} answered {(int)response.StatusCode} without a session.");
            Assert.Empty(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
    }

    private static List<RouteEndpoint> Endpoints(CretFlowApplication application) =>
        application.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

    private static bool IsStaticAsset(RouteEndpoint endpoint) =>
        endpoint.Metadata.Any(metadata => metadata.GetType().FullName == "Microsoft.AspNetCore.StaticAssets.StaticAssetDescriptor");

    private static IEnumerable<string> Methods(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is { Count: > 0 } methods ? methods : [AnyMethod];

    private static IEnumerable<string> Describe(RouteEndpoint endpoint) =>
        Methods(endpoint).Select(method => $"{method} {endpoint.RoutePattern.RawText}");

    private static string SamplePath(RouteEndpoint endpoint) =>
        "/" + string.Join('/', endpoint.RoutePattern.PathSegments.Select(segment => segment.IsSimple && segment.Parts[0] is Microsoft.AspNetCore.Routing.Patterns.RoutePatternLiteralPart literal ? literal.Content : "sample"));
}

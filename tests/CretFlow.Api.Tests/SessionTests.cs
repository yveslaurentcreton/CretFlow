using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using CretFlow.Api.Access;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CretFlow.Api.Tests;

public sealed class SessionTests : IDisposable
{
    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task GetSession_NoSession_ReturnsUnauthorizedWithoutData()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var client = application.CreateClient();

        // Act
        using var response = await client.GetAsync(new Uri("/api/session", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetSession_SignedIn_ReturnsTheOwner()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory)
            .WithServices(services => services
                .AddAuthentication(SignedInOwner.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, SignedInOwner>(SignedInOwner.SchemeName, configureOptions: null));
        using var client = application.CreateClient();

        // Act
        var session = await client.GetFromJsonAsync<SessionBody>(new Uri("/api/session", UriKind.Relative), TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new SessionBody("alex", "Alex Example"), session);
    }

    private sealed record SessionBody(string UserName, string DisplayName);

    // Stands in for the owner's sign-in, which S-004 adds.
    private sealed class SignedInOwner(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "Test";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.Name, "alex"), new Claim(OwnerClaimTypes.DisplayName, "Alex Example")],
                SchemeName);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}

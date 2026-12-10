using System.Net;
using CretFlow.Api.Connections;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests;

// Secrets are write-only and tokens never leave (REQ-055): every response of a session with the connection endpoints
// and the attention items, and every log entry down to Trace, is searched for the synthetic values and for their
// protected form.
public sealed class ConnectionSecretsTests : IDisposable
{
    private const string RefreshToken = "synthetic-refresh-token-1";
    private const string SeededSecret = "synthetic-client-secret-6";
    private const string CreatedSecret = "synthetic-client-secret-2";
    private const string ReplacedSecret = "synthetic-client-secret-3";
    private const string RefusedSecret = "synthetic-client-secret-4";
    private const string GoogleSecret = "synthetic-client-secret-5";
    private const string PkceVerifier = "synthetic-pkce-verifier-1";

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task ResponsesAndLogs_EveryConnectionEndpointWithSyntheticSecrets_ContainNone()
    {
        // Arrange
        var capture = new ResponseCapture();
        // The test runs the secret expiry check itself, so the hosted check does not run it at the same time.
        using var application = new CretFlowApplication(_directory)
            .WithoutHostedService<SecretExpiryCheck>()
            .WithSyntheticProfiles()
            .WithSetting("Logging:LogLevel:Default", "Trace")
            .WithSetting("Logging:LogLevel:Microsoft.AspNetCore", "Trace")
            .WithSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore", "Trace");
        using var browser = await Browser.WithOwnerAsync(application, capture);
        var connectedId = await ConnectionSeed.ConnectedAsync(application, "Contoso", RefreshToken, SeededSecret, secretExpiresOn: DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10));
        await using (var scope = application.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<CheckSecretExpiry>().ExecuteAsync(TestContext.Current.CancellationToken);
        }

        // Act
        var createdId = await ConnectionEndpointsTests.CreateAsync(browser, ConnectionEndpointsTests.MicrosoftWeb("Fabrikam", secret: CreatedSecret));
        var googleId = await ConnectionEndpointsTests.CreateAsync(browser, ConnectionEndpointsTests.Google("Northwind Traders", GoogleSecret));
        await ConnectionEndpointsTests.AddCalendarAndPendingAuthorizationAsync(application, googleId, PkceVerifier);
        await browser.StatusAsync(HttpMethod.Get, "/api/connections");
        await browser.StatusAsync(HttpMethod.Get, $"/api/connections/{connectedId}");
        await browser.StatusAsync(HttpMethod.Get, $"/api/connections/{createdId}");
        await browser.StatusAsync(HttpMethod.Get, "/api/attention?state=open");
        await browser.StatusAsync(HttpMethod.Patch, $"/api/connections/{connectedId}", new { label = "Contoso calendar" });
        await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{connectedId}/secret", new { secret = ReplacedSecret, secretExpiresOn = "2028-01-31" });
        var refusals = new[]
        {
            await browser.StatusAsync(HttpMethod.Post, "/api/connections", new
            {
                label = "Refused",
                provider = "microsoft365",
                providerSettings = new { clientId = "client-2", tenantId = ConnectionSeed.TenantId, shape = "public", redirectChoice = "localhost" },
                secret = RefusedSecret,
            }),
            await browser.StatusAsync(HttpMethod.Post, "/api/connections", new
            {
                label = "Refused",
                provider = "microsoft365",
                providerSettings = new { clientId = SyntheticAuthorizationProfile.RefusedClientId, tenantId = ConnectionSeed.TenantId, shape = "web", redirectChoice = "public" },
                secret = RefusedSecret,
            }),
            await browser.StatusAsync(HttpMethod.Post, "/api/connections", new { label = "Contoso calendar", provider = "google", providerSettings = new { clientId = "client-3", calendarAccess = "owned", redirectChoice = "public" }, secret = RefusedSecret }),
            await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{googleId}/secret", new { secret = RefusedSecret, secretExpiresOn = "2028-01-31" }),
            await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{connectedId}/secret", new { secret = new string('x', 513) + RefusedSecret }),
        };
        await browser.StatusAsync(HttpMethod.Get, "/api/connections");
        var stored = ConnectionSeed.StoredValues(_directory, "Contoso calendar");
        await browser.StatusAsync(HttpMethod.Delete, $"/api/connections/{googleId}");
        await browser.StatusAsync(HttpMethod.Get, "/api/attention?state=resolved");

        // Assert
        Assert.All(refusals, status => Assert.True(status is HttpStatusCode.BadRequest or HttpStatusCode.Conflict, $"A refusal answered {status}."));
        string[] forbidden = [RefreshToken, SeededSecret, CreatedSecret, ReplacedSecret, RefusedSecret, GoogleSecret, PkceVerifier, stored.RefreshToken!, stored.ClientSecret!];
        var responses = capture.Responses;
        Assert.True(responses.Count >= 15, $"Only {responses.Count} responses were captured.");
        Assert.Contains(responses, response => response.Contains("\"secretSet\":true", StringComparison.Ordinal));
        Assert.Contains(responses, response => response.Contains("\"warning\":\"secretExpiresSoon\"", StringComparison.Ordinal));
        Assert.Contains(responses, response => response.Contains("\"kind\":\"connection.secretExpiresSoon\"", StringComparison.Ordinal));
        Assert.Contains(application.Logs.Entries, entry => entry.Message.Contains("The secret expiry check opened or resolved", StringComparison.Ordinal));
        Assert.Contains(application.Logs.Entries, entry => entry.Category.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) && entry.Message.Contains("INSERT INTO \"Connections\"", StringComparison.Ordinal));
        foreach (var value in forbidden)
        {
            Assert.DoesNotContain(responses, response => response.Contains(value, StringComparison.Ordinal));
            Assert.DoesNotContain(application.Logs.Entries, entry => entry.Message.Contains(value, StringComparison.Ordinal) || entry.Exception?.ToString().Contains(value, StringComparison.Ordinal) == true);
        }
    }
}

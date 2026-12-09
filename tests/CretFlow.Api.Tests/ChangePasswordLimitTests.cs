using System.Net;
using System.Net.Http.Json;
using CretFlow.Api.Data;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// A hijacked session must not allow unlimited guesses of the current password.
public sealed class ChangePasswordLimitTests : IDisposable
{
    private const string WrongPassword = "not-the-example-password";
    private const string NewPassword = "example-password-2";
    private static readonly TimeSpan RateLimitWindow = TimeSpan.FromMinutes(1);

    private readonly TestDirectory _directory = new();

    // Starts at the real time only so the cookie jar keeps the cookies it is given; no test waits for time to pass.
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task ChangePassword_TenWrongCurrentPasswords_LocksTheAccountForSignInAndChange()
    {
        // Arrange
        using var application = Application();
        using var browser = await OwnerAsync(application);

        // Act
        var statuses = new List<HttpStatusCode>();
        for (var i = 1; i <= 10; i++)
        {
            statuses.Add(await browser.StatusAsync(HttpMethod.Put, "/api/session/password", new { currentPassword = WrongPassword, newPassword = NewPassword }));
            if (i % 5 == 0)
            {
                _clock.Advance(RateLimitWindow);
            }
        }

        var tenthAt = _clock.GetUtcNow() - RateLimitWindow;
        using var rightPassword = await browser.SendAsync(HttpMethod.Put, "/api/session/password", new { currentPassword = Browser.OwnerPassword, newPassword = NewPassword });
        using var other = new Browser(application);
        var signIn = await other.SignInAsync();

        // Assert
        Assert.All(statuses.Take(9), status => Assert.Equal(HttpStatusCode.BadRequest, status));
        Assert.Equal((HttpStatusCode)423, statuses[9]);
        Assert.Equal((HttpStatusCode)423, rightPassword.StatusCode);
        var problem = await rightPassword.Content.ReadFromJsonAsync<LockoutBody>(TestContext.Current.CancellationToken);
        Assert.Equal(tenthAt + TimeSpan.FromMinutes(15), problem?.LockedUntil);
        Assert.Equal((HttpStatusCode)423, signIn);
    }

    [Fact]
    public async Task ChangePassword_AfterFailedSignIns_SharesTheSignInRateLimit()
    {
        // Arrange
        using var application = Application();
        using var browser = await OwnerAsync(application);
        using var other = new Browser(application);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await other.SignInAsync(password: WrongPassword));
        }

        // Act
        var fourth = await browser.StatusAsync(HttpMethod.Put, "/api/session/password", new { currentPassword = WrongPassword, newPassword = NewPassword });
        var fifth = await browser.StatusAsync(HttpMethod.Put, "/api/session/password", new { currentPassword = WrongPassword, newPassword = NewPassword });
        using var sixth = await browser.SendAsync(HttpMethod.Put, "/api/session/password", new { currentPassword = Browser.OwnerPassword, newPassword = NewPassword });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, fourth);
        Assert.Equal(HttpStatusCode.BadRequest, fifth);
        Assert.Equal(HttpStatusCode.TooManyRequests, sixth.StatusCode);
        Assert.Equal("60", sixth.Headers.GetValues("Retry-After").Single());
    }

    [Fact]
    public async Task ChangePassword_RightCurrentPassword_ClearsTheFailedAttempts()
    {
        // Arrange
        using var application = Application();
        using var browser = await OwnerAsync(application);
        Assert.Equal(HttpStatusCode.BadRequest, await browser.StatusAsync(HttpMethod.Put, "/api/session/password", new { currentPassword = WrongPassword, newPassword = NewPassword }));

        // Act
        var status = await browser.StatusAsync(HttpMethod.Put, "/api/session/password", new { currentPassword = Browser.OwnerPassword, newPassword = NewPassword });

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Equal(0L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT AccessFailedCount FROM AspNetUsers"));
    }

    private CretFlowApplication Application() =>
        new CretFlowApplication(_directory).WithTimeProvider(_clock).WithoutHostedService<DailyBackupService>();

    // The setup shares the rate limit as well, so the clock moves on to a fresh window after it.
    private async Task<Browser> OwnerAsync(CretFlowApplication application)
    {
        var browser = await Browser.WithOwnerAsync(application);
        _clock.Advance(RateLimitWindow);
        return browser;
    }

    private sealed record LockoutBody(DateTimeOffset LockedUntil);
}

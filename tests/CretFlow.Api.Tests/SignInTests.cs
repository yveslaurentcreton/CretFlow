using System.Net;
using System.Net.Http.Json;
using CretFlow.Api.Data;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

public sealed class SignInTests : IDisposable
{
    private static readonly TimeSpan SignInRateLimitWindow = TimeSpan.FromMinutes(1);

    private readonly TestDirectory _directory = new();

    // Starts at the real time only so the cookie jar keeps the cookies it is given; no test waits for time to pass.
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task SignIn_CorrectCredentials_StartsASessionCookieThatLastsFourteenDays()
    {
        // Arrange
        using var application = Application();
        await SetUpOwnerAndSignOutAsync(application);
        using var browser = new Browser(application);

        // Act
        using var response = await browser.SignInResponseAsync();

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var cookie = SessionCookie(response);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"expires={_clock.GetUtcNow().AddDays(14):R}", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SignIn_HttpPublicUrl_SessionCookieIsNotMarkedSecure()
    {
        // Arrange
        using var application = Application().WithSetting("CRETFLOW_PUBLIC_URL", "http://localhost:8080");
        await SetUpOwnerAndSignOutAsync(application);
        using var browser = new Browser(application, new Uri("http://localhost/"));

        // Act
        using var response = await browser.SignInResponseAsync();

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.DoesNotContain("secure", SessionCookie(response), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Session_UsedWithinFourteenDays_StaysSignedInUntilFourteenDaysWithoutUse()
    {
        // Arrange
        using var application = Application();
        await SetUpOwnerAndSignOutAsync(application);
        using var browser = new Browser(application);
        await browser.SignInAsync();

        // Act
        _clock.Advance(TimeSpan.FromDays(13));
        var afterThirteenDays = await browser.StatusAsync(HttpMethod.Get, "/api/session");
        _clock.Advance(TimeSpan.FromDays(13));
        var afterAnotherThirteenDays = await browser.StatusAsync(HttpMethod.Get, "/api/session");
        _clock.Advance(TimeSpan.FromDays(14) + TimeSpan.FromMinutes(1));
        var afterFourteenDaysUnused = await browser.StatusAsync(HttpMethod.Get, "/api/session");

        // Assert
        Assert.Equal(HttpStatusCode.OK, afterThirteenDays);
        Assert.Equal(HttpStatusCode.OK, afterAnotherThirteenDays);
        Assert.Equal(HttpStatusCode.Unauthorized, afterFourteenDaysUnused);
    }

    [Fact]
    public async Task SignIn_NotKeptSignedIn_StartsASessionCookieWithoutExpiry()
    {
        // Arrange
        using var application = Application();
        await SetUpOwnerAndSignOutAsync(application);
        using var browser = new Browser(application);

        // Act
        using var response = await browser.SignInResponseAsync(keepSignedIn: false);

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.DoesNotContain("expires=", SessionCookie(response), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SignIn_WrongPasswordOrUnknownUserName_GivesTheSameAnswer()
    {
        // Arrange
        using var application = Application();
        await SetUpOwnerAndSignOutAsync(application);
        using var browser = new Browser(application);

        // Act
        using var wrongPassword = await browser.SignInResponseAsync(password: "not-the-example-password");
        using var unknownUser = await browser.SignInResponseAsync(userName: "robin@example.com");

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownUser.StatusCode);
        Assert.Equal(
            await wrongPassword.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
            await unknownUser.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await browser.StatusAsync(HttpMethod.Get, "/api/session"));
    }

    [Fact]
    public async Task SignIn_CorrectPasswordAfterTenFailures_IsRefusedUntilTheLockoutEnds()
    {
        // Arrange
        using var application = Application();
        await SetUpOwnerAndSignOutAsync(application);
        using var browser = new Browser(application);
        var tenthFailureAt = await FailTenTimesAsync(browser);

        // Act
        _clock.Advance(SignInRateLimitWindow);
        using var duringLockout = await browser.SignInResponseAsync();
        _clock.SetUtcNow(tenthFailureAt + TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1));
        var afterLockout = await browser.SignInAsync();

        // Assert
        Assert.Equal((HttpStatusCode)423, duringLockout.StatusCode);
        var problem = await duringLockout.Content.ReadFromJsonAsync<LockoutBody>(TestContext.Current.CancellationToken);
        Assert.Equal(tenthFailureAt + TimeSpan.FromMinutes(15), problem?.LockedUntil);
        Assert.Equal(HttpStatusCode.NoContent, afterLockout);
        Assert.Equal(HttpStatusCode.OK, await browser.StatusAsync(HttpMethod.Get, "/api/session"));
    }

    [Fact]
    public async Task SignIn_MoreThanFivePerMinuteFromOneAddress_IsRefusedUntilTheWindowPasses()
    {
        // Arrange
        using var application = Application();
        await SetUpOwnerAndSignOutAsync(application);
        using var browser = new Browser(application);
        for (var i = 0; i < 5; i++)
        {
            using var allowed = await browser.SignInResponseAsync(password: "not-the-example-password");
            Assert.Equal(HttpStatusCode.Unauthorized, allowed.StatusCode);
        }

        // Act
        using var sixth = await browser.SignInResponseAsync();
        _clock.Advance(TimeSpan.FromSeconds(59));
        using var stillInTheWindow = await browser.SignInResponseAsync();
        _clock.Advance(TimeSpan.FromSeconds(1));
        using var nextWindow = await browser.SignInResponseAsync();

        // Assert
        Assert.Equal(HttpStatusCode.TooManyRequests, sixth.StatusCode);
        Assert.Equal("60", sixth.Headers.GetValues("Retry-After").Single());
        Assert.Equal(HttpStatusCode.TooManyRequests, stillInTheWindow.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, nextWindow.StatusCode);
    }

    [Fact]
    public async Task SignIn_WithoutAntiforgeryToken_ReturnsBadRequestAndStartsNoSession()
    {
        // Arrange
        using var application = Application();
        await SetUpOwnerAndSignOutAsync(application);
        using var browser = new Browser(application) { SendsAntiforgeryToken = false };

        // Act
        using var response = await browser.SignInResponseAsync();

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(browser.Cookie("CretFlow.Session"));
        Assert.Equal(HttpStatusCode.Unauthorized, await browser.StatusAsync(HttpMethod.Get, "/api/session"));
    }

    private CretFlowApplication Application() =>
        new CretFlowApplication(_directory).WithTimeProvider(_clock).WithoutHostedService<DailyBackupService>();

    private static async Task SetUpOwnerAndSignOutAsync(CretFlowApplication application)
    {
        using var owner = await Browser.WithOwnerAsync(application);
        Assert.Equal(HttpStatusCode.NoContent, await owner.StatusAsync(HttpMethod.Delete, "/api/session"));
    }

    // Five attempts fit in one rate-limit window, so the clock moves on to the next window after five.
    private async Task<DateTimeOffset> FailTenTimesAsync(Browser browser)
    {
        for (var i = 1; i <= 10; i++)
        {
            using var failed = await browser.SignInResponseAsync(password: "not-the-example-password");
            Assert.Equal(i < 10 ? HttpStatusCode.Unauthorized : (HttpStatusCode)423, failed.StatusCode);
            if (i == 10)
            {
                return _clock.GetUtcNow();
            }

            if (i % 5 == 0)
            {
                _clock.Advance(SignInRateLimitWindow);
            }
        }

        throw new InvalidOperationException("Unreachable: the loop returns at the tenth attempt.");
    }

    private static string SessionCookie(HttpResponseMessage response) =>
        Assert.Single(response.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("CretFlow.Session=", StringComparison.Ordinal));

    private sealed record LockoutBody(DateTimeOffset LockedUntil);
}

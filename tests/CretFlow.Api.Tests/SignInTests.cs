using System.Net;
using System.Net.Http.Json;
using CretFlow.Api.Data;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

public sealed class SignInTests : IDisposable
{
    private const int SignInRateLimitWindowAttempts = 5;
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
    public async Task SignIn_WrongPasswordsSentTogether_CountsEveryFailureAndLocksAtTheTenth()
    {
        // Arrange
        var hasher = new PasswordHasherProbe();
        using var application = PasswordHasherProbe.Install(Application(), hasher);
        await SetUpOwnerAndSignOutAsync(application);

        // Act
        var first = await SignInTogetherAsync(application, SignInRateLimitWindowAttempts);
        var countAfterFirst = FailedSignInCount();
        _clock.Advance(SignInRateLimitWindow);
        var second = await SignInTogetherAsync(application, SignInRateLimitWindowAttempts);
        _clock.Advance(SignInRateLimitWindow);
        using var browser = new Browser(application);
        using var rightPassword = await browser.SignInResponseAsync();

        // Assert
        Assert.All(first, status => Assert.Equal(HttpStatusCode.Unauthorized, status));
        Assert.Equal((long)SignInRateLimitWindowAttempts, countAfterFirst);
        Assert.Equal(4, second.Count(status => status == HttpStatusCode.Unauthorized));
        Assert.Equal(1, second.Count(status => status == (HttpStatusCode)423));
        Assert.Equal((HttpStatusCode)423, rightPassword.StatusCode);
        Assert.Equal(1, hasher.MostAtOnce);
    }

    [Fact]
    public async Task SignIn_UnknownUserName_ChecksAPasswordHashLikeTheOwnersName()
    {
        // Arrange
        var hasher = new PasswordHasherProbe();
        using var application = PasswordHasherProbe.Install(Application(), hasher);
        await SetUpOwnerAndSignOutAsync(application);
        using var browser = new Browser(application);

        // Act
        var before = hasher.Verifications;
        using var ownerName = await browser.SignInResponseAsync(password: "not-the-example-password");
        var afterOwnerName = hasher.Verifications;
        using var unknownName = await browser.SignInResponseAsync(userName: "robin@example.com", password: "not-the-example-password");
        var afterUnknownName = hasher.Verifications;

        // Assert
        Assert.Equal(1, afterOwnerName - before);
        Assert.Equal(1, afterUnknownName - afterOwnerName);
    }

    [Fact]
    public async Task SignIn_UnknownUserNames_CountTowardsTheLockout()
    {
        // Arrange
        using var application = Application();
        await SetUpOwnerAndSignOutAsync(application);
        using var browser = new Browser(application);

        // Act
        var tenthFailureAt = await FailTenTimesAsync(browser, userName: "robin@example.com");
        _clock.Advance(SignInRateLimitWindow);
        using var rightPassword = await browser.SignInResponseAsync();

        // Assert
        Assert.Equal((HttpStatusCode)423, rightPassword.StatusCode);
        var problem = await rightPassword.Content.ReadFromJsonAsync<LockoutBody>(TestContext.Current.CancellationToken);
        Assert.Equal(tenthFailureAt + TimeSpan.FromMinutes(15), problem?.LockedUntil);
    }

    [Fact]
    public async Task SignIn_OwnerNameOrUnknownName_GetTheSameAnswerBeforeAndDuringALockout()
    {
        // Arrange
        using var application = Application();
        await SetUpOwnerAndSignOutAsync(application);
        using var browser = new Browser(application);

        // Act
        var ownerBefore = await AnswerAsync(browser, Browser.OwnerUserName, "not-the-example-password");
        var unknownBefore = await AnswerAsync(browser, "robin@example.com", "not-the-example-password");
        _clock.Advance(SignInRateLimitWindow);
        await FailTenTimesAsync(browser, startAt: 3);
        _clock.Advance(SignInRateLimitWindow);
        var ownerDuring = await AnswerAsync(browser, Browser.OwnerUserName, Browser.OwnerPassword);
        var unknownDuring = await AnswerAsync(browser, "robin@example.com", "not-the-example-password");

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, ownerBefore.Status);
        Assert.Equal(ownerBefore, unknownBefore);
        Assert.Equal((HttpStatusCode)423, ownerDuring.Status);
        Assert.Equal(ownerDuring, unknownDuring);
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

    // The setup shares the sign-in rate limit, so the clock moves on to a fresh window after it.
    private async Task SetUpOwnerAndSignOutAsync(CretFlowApplication application)
    {
        using var owner = await Browser.WithOwnerAsync(application);
        Assert.Equal(HttpStatusCode.NoContent, await owner.StatusAsync(HttpMethod.Delete, "/api/session"));
        _clock.Advance(SignInRateLimitWindow);
    }

    // Five attempts fit in one rate-limit window, so the clock moves on to the next window after five.
    private async Task<DateTimeOffset> FailTenTimesAsync(Browser browser, string userName = Browser.OwnerUserName, int startAt = 1)
    {
        for (var i = startAt; i <= 10; i++)
        {
            using var failed = await browser.SignInResponseAsync(userName, password: "not-the-example-password");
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

    // Browsers that are ready at once send their wrong passwords together.
    private static async Task<HttpStatusCode[]> SignInTogetherAsync(CretFlowApplication application, int count)
    {
        var browsers = Enumerable.Range(0, count).Select(_ => new Browser(application)).ToList();
        try
        {
            foreach (var browser in browsers)
            {
                await browser.StatusAsync(HttpMethod.Get, "/api/session");
            }

            return await Task.WhenAll(browsers.Select(browser => browser.StatusAsync(
                HttpMethod.Post,
                "/api/session",
                new { userName = Browser.OwnerUserName, password = "not-the-example-password", keepSignedIn = true })));
        }
        finally
        {
            browsers.ForEach(browser => browser.Dispose());
        }
    }

    private long FailedSignInCount() => (long)SqliteFile.Scalar(_directory.DatabasePath, "SELECT AccessFailedCount FROM AspNetUsers")!;

    // What a caller can tell apart: the status, the body without its per-request trace id, the content type and
    // the cookies set.
    private static async Task<Answer> AnswerAsync(Browser browser, string userName, string password)
    {
        using var response = await browser.SignInResponseAsync(userName, password);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        if (body.Length > 0)
        {
            var json = System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject();
            json.Remove("traceId");
            body = json.ToJsonString();
        }

        var cookies = response.Headers.TryGetValues("Set-Cookie", out var setCookies)
            ? string.Join('|', setCookies.Select(cookie => cookie.Split('=')[0]).Order(StringComparer.Ordinal))
            : "";
        return new Answer(response.StatusCode, body, response.Content.Headers.ContentType?.ToString() ?? "", cookies);
    }

    private static string SessionCookie(HttpResponseMessage response) =>
        Assert.Single(response.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("CretFlow.Session=", StringComparison.Ordinal));

    private sealed record LockoutBody(DateTimeOffset LockedUntil);

    private sealed record Answer(HttpStatusCode Status, string Body, string ContentType, string Cookies);
}

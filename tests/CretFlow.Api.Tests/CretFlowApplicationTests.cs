using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using CretFlow.Api.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// Sends a stop signal to the test process itself, so it runs alone: without the fix, every application that runs at
// that moment would stop.
[CollectionDefinition(DisableParallelization = true)]
public sealed class ProcessSignalTests;

[Collection(typeof(ProcessSignalTests))]
public sealed class CretFlowApplicationTests : IDisposable
{
    private static readonly TimeSpan SignInRateLimitWindow = TimeSpan.FromMinutes(1);

    // How long a stop that the signal caused may take to show. The host's console lifetime requests it in the same
    // signal callback as the test's own handler, so it shows at once.
    private static readonly TimeSpan StopShowsWithin = TimeSpan.FromSeconds(1);

    private readonly TestDirectory _directory = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);

    public void Dispose() => _directory.Dispose();

    // A test's application stops when the test disposes it. A stop signal to the test process, such as a kill that
    // stops a test loop beside it, must not stop it halfway: the in-memory server does not wait for the requests in
    // flight, so a sign-in would answer 500 once its services are disposed.
    [Fact]
    public async Task SignIn_TestProcessGetsAStopSignal_TheApplicationKeepsAnsweringUntilTheTestDisposesIt()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Sends a POSIX stop signal to the test process.");

        // Arrange
        using var application = new CretFlowApplication(_directory).WithTimeProvider(_clock).WithoutHostedService<DailyBackupService>();
        using (var owner = await Browser.WithOwnerAsync(application))
        {
            Assert.Equal(HttpStatusCode.NoContent, await owner.StatusAsync(HttpMethod.Delete, "/api/session"));
        }

        _clock.Advance(SignInRateLimitWindow);
        using var browser = new Browser(application);
        using var before = await browser.SignInResponseAsync(password: "not-the-example-password");
        var stopping = application.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;

        // Act
        var signalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            // The test process goes on, whatever the application does with the signal.
            context.Cancel = true;
            signalled.TrySetResult();
        }))
        {
            using var kill = Process.Start("kill", ["-TERM", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
            await kill.WaitForExitAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, kill.ExitCode);
            await signalled.Task.WaitAsync(Eventually.Timeout, TestContext.Current.CancellationToken);
            await Task.Delay(StopShowsWithin, TestContext.Current.CancellationToken);
        }

        // Checked before the next request, which a stopped application would not answer.
        Assert.False(stopping.IsCancellationRequested, "The stop signal stopped the test's application.");
        using var after = await browser.SignInResponseAsync(password: "not-the-example-password");

        // Assert
        Assert.Equal(HttpStatusCode.Unauthorized, before.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        Assert.Equal(2L, SqliteFile.Scalar(_directory.DatabasePath, "SELECT AccessFailedCount FROM AspNetUsers"));
    }
}

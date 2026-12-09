using System.Net;
using CretFlow.Api.Access;
using Microsoft.Extensions.DependencyInjection;

namespace CretFlow.Api.Tests;

public sealed class ResetPasswordCommandTests : IDisposable
{
    private const string NewPassword = "example-password-3";

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task RunAsync_NewPasswordTwice_ReplacesThePasswordAndEndsEverySession()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var browser = await Browser.WithOwnerAsync(application);
        using var output = new StringWriter();

        // Act
        var exitCode = await RunAsync(application, $"{NewPassword}\n{NewPassword}\n", output);

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Contains("every session has ended", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(NewPassword, output.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, await browser.StatusAsync(HttpMethod.Get, "/api/session"));
        Assert.Equal(HttpStatusCode.Unauthorized, await browser.SignInAsync());
        Assert.Equal(HttpStatusCode.NoContent, await browser.SignInAsync(password: NewPassword));
    }

    [Fact]
    public async Task RunAsync_LockedOutOwner_EndsTheLockout()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using (await Browser.WithOwnerAsync(application))
        {
        }

        SqliteFile.Execute(_directory.DatabasePath, "UPDATE AspNetUsers SET LockoutEnd = '9999-12-31 00:00:00+00:00'");
        using var browser = new Browser(application);

        // Act
        var exitCode = await RunAsync(application, $"{NewPassword}\n{NewPassword}\n", TextWriter.Null);

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Equal(HttpStatusCode.NoContent, await browser.SignInAsync(password: NewPassword));
    }

    [Theory]
    [InlineData("example-password-3\nexample-password-4\n", "do not match")]
    [InlineData("too-short\ntoo-short\n", "not accepted")]
    [InlineData("", "do not match")]
    public async Task RunAsync_UnusableNewPassword_ChangesNothing(string typed, string expectedMessage)
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var browser = await Browser.WithOwnerAsync(application);
        using var output = new StringWriter();

        // Act
        var exitCode = await RunAsync(application, typed, output);

        // Assert
        Assert.Equal(1, exitCode);
        Assert.Contains(expectedMessage, output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Nothing was changed", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, await browser.StatusAsync(HttpMethod.Get, "/api/session"));
    }

    [Fact]
    public async Task RunAsync_NoOwnerYet_PointsToTheSetupScreen()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        application.Start();
        using var output = new StringWriter();

        // Act
        var exitCode = await RunAsync(application, $"{NewPassword}\n{NewPassword}\n", output);

        // Assert
        Assert.Equal(1, exitCode);
        Assert.Contains("no owner yet", output.ToString(), StringComparison.Ordinal);
    }

    private static async Task<int> RunAsync(CretFlowApplication application, string typed, TextWriter output)
    {
        await using var scope = application.Services.CreateAsyncScope();
        var command = scope.ServiceProvider.GetRequiredService<ResetPasswordCommand>();
        return await command.RunAsync([], new StringReader(typed), output, TestContext.Current.CancellationToken);
    }
}

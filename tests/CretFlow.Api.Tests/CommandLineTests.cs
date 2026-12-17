using System.Diagnostics;

namespace CretFlow.Api.Tests;

// S-056: an argument the application does not know stops it with a message and a non-zero exit code, before any host is
// built, instead of starting a second instance. Every argument that works today keeps working: the commands
// (healthcheck, migrate with its option, reset-password, each checking its own arguments as before) and the settings the
// host reads from the command line, as the in-memory test host passes them (--key=value) and as ASP.NET Core takes them.
public sealed class CommandLineTests : IDisposable
{
    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(30);

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Theory]
    [InlineData]
    [InlineData("healthcheck")]
    [InlineData("migrate")]
    [InlineData("migrate", "--release-lock")]
    [InlineData("migrate", "--other")]
    [InlineData("reset-password")]
    [InlineData("reset-password", "--other")]
    [InlineData("--environment=Development", "--applicationName=CretFlow.Api", "--contentRoot=/srv")]
    [InlineData("--urls", "http://127.0.0.1:0")]
    [InlineData("/urls", "http://127.0.0.1:0")]
    [InlineData("/urls=http://127.0.0.1:0", "-environment=Development", "CRETFLOW_DEMO=false")]
    [InlineData("--CRETFLOW_PUBLIC_URL=https://cretflow.contoso.example/?a=b")]
    public void UnknownArgument_ArgumentsThatWorkToday_NoneIsUnknown(params string[] args)
    {
        // Act
        var unknown = CommandLine.UnknownArgument(args);

        // Assert
        Assert.Null(unknown);
    }

    // Each of these the host ignores today, so the application started as if it had none.
    [Theory]
    [InlineData("--help", "--help")]
    [InlineData("-h", "-h")]
    [InlineData("help", "help")]
    [InlineData("--version", "--version")]
    [InlineData("version", "version")]
    [InlineData("serve", "serve")]
    [InlineData("now", "healthcheck", "now")]
    [InlineData("--verbose", "--urls=http://127.0.0.1:0", "--verbose")]
    [InlineData("-v", "-v", "--urls=http://127.0.0.1:0")]
    public void UnknownArgument_ArgumentsTheHostWouldIgnore_NamesTheFirst(string expected, params string[] args)
    {
        // Act
        var unknown = CommandLine.UnknownArgument(args);

        // Assert
        Assert.Equal(expected, unknown);
    }

    [Fact]
    public void Refusal_UnknownArgument_NamesItAndEveryCommand()
    {
        // Act
        var refusal = CommandLine.Refusal("--help");

        // Assert
        Assert.Contains("--help", refusal, StringComparison.Ordinal);
        Assert.Contains("healthcheck", refusal, StringComparison.Ordinal);
        Assert.Contains("migrate [--release-lock]", refusal, StringComparison.Ordinal);
        Assert.Contains("reset-password", refusal, StringComparison.Ordinal);
        Assert.Contains("CRETFLOW_", refusal, StringComparison.Ordinal);
    }

    // The application as the container runs it, with every setting a start needs: an unknown argument ends it at once with
    // exit code 2 and the message, before a host is built, so nothing is written to its data directory and nothing
    // listens.
    [Theory]
    [InlineData("--help")]
    [InlineData("help")]
    [InlineData("healthcheck", "now")]
    public async Task Main_UnknownArgument_StopsWithTheMessageAndExitCodeTwoBeforeAHostStarts(params string[] args)
    {
        // Arrange
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        start.ArgumentList.Add(typeof(CommandLine).Assembly.Location);
        foreach (var argument in args)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["CRETFLOW_PUBLIC_URL"] = CretFlowApplication.PublicUrl;
        start.Environment["CRETFLOW_DATA_DIR"] = _directory.DataDirectory;
        start.Environment["CRETFLOW_KEYS_DIR"] = _directory.KeysDirectory;
        start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment.Remove("ASPNETCORE_HTTP_PORTS");
        start.Environment.Remove("OTEL_EXPORTER_OTLP_ENDPOINT");

        // Act
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(ProcessTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        {
            // Started as a server instead: ended here, by its own process id, and reported.
            process.Kill(entireProcessTree: true);
            Assert.Fail($"The application did not stop within {ProcessTimeout.TotalSeconds:0} seconds; it started instead. Output: {await output}");
        }

        // Assert
        Assert.Equal(2, process.ExitCode);
        Assert.Equal(CommandLine.Refusal(args[^1]), (await error).Trim());
        Assert.Equal("", (await output).Trim());
        Assert.False(Directory.Exists(_directory.DataDirectory) && Directory.EnumerateFileSystemEntries(_directory.DataDirectory).Any());
        Assert.False(Directory.Exists(_directory.KeysDirectory) && Directory.EnumerateFileSystemEntries(_directory.KeysDirectory).Any());
    }
}

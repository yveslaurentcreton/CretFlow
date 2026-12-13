using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace CretFlow.Api.Tests;

// A stop waits for the runs under way up to the host's shutdown timeout (FlowScheduler). A container runtime kills the
// process when its own stop timeout ends, 10 seconds by default in Docker, so the compose example and the plain
// `docker run` of the installation guide must grant more than the host's timeout, or the wait is cut short.
public sealed partial class ContainerStopTests : IDisposable
{
    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void ComposeExample_StopGracePeriod_IsLongerThanTheHostsShutdownTimeout()
    {
        // Arrange
        var shutdownTimeout = HostShutdownTimeout();
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot().FullName, "compose.yaml"));

        // Act
        var match = StopGracePeriod().Match(compose);

        // Assert
        Assert.True(match.Success, "compose.yaml sets no stop_grace_period in seconds.");
        Assert.True(Seconds(match) > shutdownTimeout, $"stop_grace_period {match.Value} is not longer than the host's shutdown timeout of {shutdownTimeout}.");
    }

    [Fact]
    public void InstallationGuide_DockerRun_GrantsAStopTimeoutLongerThanTheHostsShutdownTimeout()
    {
        // Arrange
        var shutdownTimeout = HostShutdownTimeout();
        var guide = File.ReadAllText(Path.Combine(RepositoryRoot().FullName, "docs", "installation.md"));

        // Act
        var match = StopTimeout().Match(guide);

        // Assert
        Assert.True(match.Success, "docs/installation.md names no --stop-timeout for docker run.");
        Assert.True(Seconds(match) > shutdownTimeout, $"{match.Value} is not longer than the host's shutdown timeout of {shutdownTimeout}.");
    }

    private TimeSpan HostShutdownTimeout()
    {
        using var application = new CretFlowApplication(_directory);
        return application.Services.GetRequiredService<IOptions<HostOptions>>().Value.ShutdownTimeout;
    }

    private static TimeSpan Seconds(Match match) => TimeSpan.FromSeconds(int.Parse(match.Groups["seconds"].Value, CultureInfo.InvariantCulture));

    [GeneratedRegex(@"^\s+stop_grace_period:\s*(?<seconds>\d+)s\s*$", RegexOptions.Multiline)]
    private static partial Regex StopGracePeriod();

    [GeneratedRegex(@"--stop-timeout[ =](?<seconds>\d+)\b")]
    private static partial Regex StopTimeout();

    private static DirectoryInfo RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "CretFlow.slnx")))
            {
                return directory;
            }
        }

        throw new InvalidOperationException($"No CretFlow.slnx found above {AppContext.BaseDirectory}.");
    }
}

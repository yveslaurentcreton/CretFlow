namespace CretFlow.Api.Tests;

// The documentation lists every host CretFlow connects to (REQ-056), on the mirror's page and on the page of outbound
// connections, so the owner can restrict outbound traffic to them.
public sealed class MirrorDocumentationTests
{
    // REQ-056: accounts.google.com is reached by the browser only; the others by CretFlow itself.
    public static TheoryData<string> Hosts { get; } = new()
    {
        "login.microsoftonline.com",
        "graph.microsoft.com",
        "oauth2.googleapis.com",
        "accounts.google.com",
        "www.googleapis.com",
    };

    [Theory]
    [MemberData(nameof(Hosts))]
    public void MirrorPage_EveryOutboundHost_IsListed(string host)
    {
        // Act
        var page = File.ReadAllText(Path.Combine(RepositoryRoot().FullName, "docs", "mirror.md"));

        // Assert
        Assert.Contains($"`{host}`", page, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public void OutboundHostsPage_EveryOutboundHost_IsListed(string host)
    {
        // Act
        var page = File.ReadAllText(Path.Combine(RepositoryRoot().FullName, "docs", "outbound-hosts.md"));

        // Assert
        Assert.Contains($"`{host}`", page, StringComparison.Ordinal);
    }

    [Fact]
    public void MirrorPage_OtlpEndpoint_IsNamed()
    {
        // Act
        var page = File.ReadAllText(Path.Combine(RepositoryRoot().FullName, "docs", "mirror.md"));

        // Assert
        Assert.Contains("OTLP endpoint", page, StringComparison.Ordinal);
    }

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

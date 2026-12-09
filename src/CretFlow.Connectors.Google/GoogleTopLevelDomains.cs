using System.Collections.Frozen;

namespace CretFlow.Connectors.Google;

// The delegated top-level domains, from a snapshot of IANA's list embedded in this assembly
// (https://data.iana.org/TLD/tlds-alpha-by-domain.txt). The snapshot is refreshed by hand; a domain delegated after
// it only means that CretFlow offers the localhost redirect for a host under it.
public static class GoogleTopLevelDomains
{
    private const string ResourceName = "CretFlow.Connectors.Google.TopLevelDomains.txt";

    private static readonly Lazy<Snapshot> Loaded = new(Load);

    // The snapshot's first line, for example "# Version 2026120900, Last Updated ...".
    public static string Version => Loaded.Value.Version;

    public static int Count => Loaded.Value.Domains.Count;

    // A top-level domain in ASCII (an internationalized one in its xn-- form), in any case.
    public static bool IsDelegated(string topLevelDomain) => Loaded.Value.Domains.Contains(topLevelDomain);

    private static Snapshot Load()
    {
        using var stream = typeof(GoogleTopLevelDomains).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The resource {ResourceName} is missing.");
        using var reader = new StreamReader(stream);
        var lines = reader.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var version = lines.FirstOrDefault(line => line.StartsWith('#')) ?? "";
        var domains = lines.Where(line => !line.StartsWith('#')).ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        return new Snapshot(version, domains);
    }

    private sealed record Snapshot(string Version, FrozenSet<string> Domains);
}

using System.Xml.Linq;

namespace CretFlow.Connectors.Tests;

internal sealed record SourceProject(
    string Name,
    string Sdk,
    IReadOnlyList<string> ProjectReferences,
    IReadOnlyList<string> PackageReferences,
    IReadOnlyList<string> FrameworkReferences)
{
    private const string SolutionFileName = "CretFlow.slnx";

    public static SourceProject Load(string name) =>
        Parse(name, Path.Combine(SourceDirectory().FullName, name, $"{name}.csproj"));

    public static IReadOnlyList<SourceProject> LoadStartingWith(string namePrefix) =>
        [.. SourceDirectory()
            .GetDirectories()
            .Where(directory => directory.Name.StartsWith(namePrefix, StringComparison.Ordinal))
            .Select(directory => Parse(directory.Name, Path.Combine(directory.FullName, $"{directory.Name}.csproj")))
            .OrderBy(project => project.Name, StringComparer.Ordinal)];

    private static SourceProject Parse(string name, string path)
    {
        var document = XDocument.Load(path);
        var root = document.Root ?? throw new InvalidOperationException($"{path} has no root element.");

        return new SourceProject(
            name,
            (string?)root.Attribute("Sdk") ?? string.Empty,
            [.. Includes(root, "ProjectReference").Select(ProjectName)],
            [.. Includes(root, "PackageReference")],
            [.. Includes(root, "FrameworkReference")]);
    }

    private static IEnumerable<string> Includes(XElement root, string itemType) =>
        root.Descendants(itemType).Select(item => (string?)item.Attribute("Include") ?? string.Empty);

    // Project references are written with backslashes, which Path does not split on Linux and macOS.
    private static string ProjectName(string include) =>
        Path.GetFileNameWithoutExtension(include.Replace('\\', '/'));

    private static DirectoryInfo SourceDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, SolutionFileName)))
            {
                return new DirectoryInfo(Path.Combine(directory.FullName, "src"));
            }
        }

        throw new InvalidOperationException($"No {SolutionFileName} found above {AppContext.BaseDirectory}.");
    }
}

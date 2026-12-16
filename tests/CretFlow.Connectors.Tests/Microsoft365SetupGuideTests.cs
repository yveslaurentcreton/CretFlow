using System.Text.RegularExpressions;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Microsoft365;

namespace CretFlow.Connectors.Tests;

// The setup guide (docs/microsoft365-setup.md, S-017) against the code that links to it and quotes it: every section
// the error catalogue points to is a heading of the guide, and its troubleshooting table lists every code of the
// catalogue with the explanation and the action the screen shows. The permissions, platforms and redirect URIs, the
// reason the Web shape is not offered and the action for an account the connection cannot use are the profile's
// (S-053). A new code, section or text fails here until the guide has it.
public sealed partial class Microsoft365SetupGuideTests
{
    private const string GuidePath = "docs/microsoft365-setup.md";

    private static readonly Lazy<string> Guide = new(() => File.ReadAllText(Path.Combine(RepositoryRoot().FullName, GuidePath)));

    // The guide's text with every run of white space as one space, so a quoted sentence may wrap.
    private static readonly Lazy<string> Prose = new(() => Whitespace().Replace(Guide.Value, " "));

    public static TheoryData<string> GuideSections() => [.. Microsoft365GuideSections.All];

    public static TheoryData<string> EntryNames() => [.. Microsoft365ErrorCatalogue.Entries.Select(entry => entry.Name)];

    [Theory]
    [MemberData(nameof(GuideSections))]
    public void Guide_EverySectionTheCodeLinksTo_IsAHeadingAnchor(string section)
    {
        // Act
        var anchors = HeadingAnchors(Guide.Value);

        // Assert
        Assert.Contains(section, anchors);
    }

    // S-058: the guide has one section about what to ask, named for the administrator of the tenant, and every link
    // inside the guide to such a section leads to it. Nothing is left of an earlier name: no heading and no link.
    [Fact]
    public void Guide_TheSectionForTheTenantsAdministrator_IsTheOnlySectionAboutWhatToAskAndEveryLinkLeadsToIt()
    {
        // Act
        var anchors = HeadingAnchors(Guide.Value).Where(anchor => anchor.StartsWith("what-to-ask", StringComparison.Ordinal)).ToList();
        var linked = WhatToAskLink().Matches(Guide.Value).Select(match => match.Groups[1].Value).ToList();

        // Assert
        Assert.Equal(["what-to-ask-the-tenants-administrator"], anchors);
        Assert.Contains("\n## What to ask the tenant's administrator\n", Guide.Value.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.NotEmpty(linked);
        Assert.All(linked, target => Assert.Equal("what-to-ask-the-tenants-administrator", target));
    }

    // S-058: a link of the guide that is named for a section about what to ask carries the name of that section's
    // heading and leads to it, so no link keeps an earlier name, and none of them leads elsewhere.
    [Fact]
    public void Guide_EveryLinkNamedForASectionAboutWhatToAsk_CarriesTheNameOfTheSectionAndLeadsToIt()
    {
        // Act
        var links = WhatToAskNamedLink().Matches(Guide.Value)
            .Select(match => (Name: Whitespace().Replace(match.Groups[1].Value, " "), Target: match.Groups[2].Value))
            .ToList();

        // Assert
        Assert.NotEmpty(links);
        Assert.All(links, link => Assert.Equal(("What to ask the tenant's administrator", "#what-to-ask-the-tenants-administrator"), link));
    }

    [Theory]
    [MemberData(nameof(EntryNames))]
    public void TroubleshootingTable_EveryCatalogueEntry_HasARowWithItsCodesExplanationActionAndSection(string entryName)
    {
        // Arrange
        var entry = Microsoft365ErrorCatalogue.Entries.Single(candidate => candidate.Name == entryName);
        var codes = entry.Codes.Concat(entry.StageErrors.Select(stageError => stageError.Error)).Distinct().ToList();

        // Act
        var row = TroubleshootingRows(Guide.Value).SingleOrDefault(candidate => candidate.Contains($"`{entry.Codes[0]}`", StringComparison.Ordinal));

        // Assert
        Assert.NotNull(row);
        var cells = row.Split('|', StringSplitOptions.TrimEntries)[1..^1];
        Assert.Equal(4, cells.Length);
        Assert.All(codes, code => Assert.Contains($"`{code}`", cells[0], StringComparison.Ordinal));
        Assert.Equal(entry.Explanation, cells[1]);
        Assert.Equal(entry.Action, cells[2]);
        if (entry.GuideSection is null)
        {
            Assert.Equal("", cells[3]);
        }
        else
        {
            Assert.EndsWith($"(#{entry.GuideSection})", cells[3], StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TroubleshootingTable_EveryCodeItLists_IsInTheCatalogue()
    {
        // Arrange
        var catalogued = Microsoft365ErrorCatalogue.Entries
            .SelectMany(entry => entry.Codes.Concat(entry.StageErrors.Select(stageError => stageError.Error)))
            .ToHashSet(StringComparer.Ordinal);

        // Act
        var listed = TroubleshootingRows(Guide.Value)
            .Select(row => row.Split('|', StringSplitOptions.TrimEntries)[1])
            .SelectMany(cell => CodeInBackticks().Matches(cell).Select(match => match.Groups[1].Value))
            .ToList();

        // Assert
        Assert.NotEmpty(listed);
        Assert.All(listed, code => Assert.Contains(code, catalogued));
    }

    [Fact]
    public void PermissionsTable_EveryPermissionOfTheSetupFacts_HasItsMeaningAsTheWizardShowsIt()
    {
        // Arrange
        var facts = new Microsoft365AuthorizationProfile().GetSetupFacts(new Uri("https://cretflow.example.com"));

        // Assert
        Assert.All(facts.Permissions, permission => Assert.Contains($"| `{permission.Name}` | {permission.Meaning} |", Guide.Value, StringComparison.Ordinal));
    }

    [Fact]
    public void Guide_PlatformsAndRedirectUris_AreTheOnesTheSetupFactsShow()
    {
        // Arrange
        var facts = new Microsoft365AuthorizationProfile().GetSetupFacts(new Uri("https://cretflow.example.com"));

        // Assert
        Assert.All(facts.Shapes, shape =>
        {
            Assert.Contains($"**{shape.Platform}**", Guide.Value, StringComparison.Ordinal);
            Assert.Contains($"`{shape.RedirectUri}`", Guide.Value, StringComparison.Ordinal);
        });
    }

    // S-053: the action for an account the connection cannot use stays the one for a tenant; the table of CretFlow's own
    // messages gives it as the wizard shows it. The API's tests hold the message of the same row.
    [Fact]
    public void MessagesFromCretFlowItself_AnAccountTheConnectionCannotUse_HasTheActionTheWizardShows()
    {
        // Arrange
        var action = new Microsoft365AuthorizationProfile().AccountRejectedAction;

        // Act
        var rows = RowsUnder(Guide.Value, "### Messages from CretFlow itself");

        // Assert
        Assert.Contains(rows, cells => cells.Length == 2 && cells[1] == action);
        Assert.Contains("tenant", action, StringComparison.Ordinal);
    }

    // S-053: why the Web shape is not offered for an http public URL on another host than localhost, as the wizard shows
    // it and the guide quotes it under Shapes.
    [Fact]
    public void Guide_WebShapeThatIsNotAllowed_QuotesTheReasonTheWizardShows()
    {
        // Act
        var facts = new Microsoft365AuthorizationProfile().GetSetupFacts(new Uri("http://cretflow.example.com/"));

        // Assert
        var web = Assert.Single(facts.Shapes, shape => shape.Shape == RegistrationShape.Web);
        Assert.False(web.Allowed);
        Assert.Contains($"\"{web.NotAllowedReason}\"", Prose.Value, StringComparison.Ordinal);
    }

    // The cells of each row of the first table under the heading, without its header and separator.
    private static List<string[]> RowsUnder(string guide, string heading)
    {
        var lines = guide.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
        var start = lines.FindIndex(line => line == heading);
        Assert.True(start >= 0, $"{GuidePath} has no heading \"{heading}\".");
        return [.. lines.Skip(start + 1)
            .SkipWhile(line => !line.StartsWith('|'))
            .TakeWhile(line => line.StartsWith('|'))
            .Skip(2)
            .Select(row => row.Split('|', StringSplitOptions.TrimEntries)[1..^1])];
    }

    // The rows of the table under the heading "Troubleshooting", without its header and separator.
    private static List<string> TroubleshootingRows(string guide)
    {
        var lines = guide.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
        var start = lines.FindIndex(line => line == "## Troubleshooting");
        Assert.True(start >= 0, $"{GuidePath} has no heading \"## Troubleshooting\".");
        return [.. lines.Skip(start + 1)
            .SkipWhile(line => !line.StartsWith('|'))
            .TakeWhile(line => line.StartsWith('|'))
            .Skip(2)];
    }

    // The anchors GitHub gives the headings outside fenced code, as scripts/check-links.mjs computes them: lower case,
    // without punctuation, spaces as hyphens. A repeated heading gets "-1", "-2" and so on.
    private static HashSet<string> HeadingAnchors(string guide)
    {
        var anchors = new HashSet<string>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var fenced = false;
        foreach (var line in guide.Split('\n').Select(line => line.TrimEnd('\r')))
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                fenced = !fenced;
                continue;
            }

            var heading = Heading().Match(line);
            if (fenced || !heading.Success)
            {
                continue;
            }

            var slug = NotInAnchor().Replace(heading.Groups[1].Value.Replace("`", "", StringComparison.Ordinal).Replace("*", "", StringComparison.Ordinal).Trim().ToLowerInvariant(), "").Replace(' ', '-');
            var count = counts.GetValueOrDefault(slug);
            counts[slug] = count + 1;
            anchors.Add(count == 0 ? slug : $"{slug}-{count}");
        }

        return anchors;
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

    [GeneratedRegex(@"^ {0,3}#{1,6}\s+(.*?)(?:\s+#+\s*)?$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"[^\p{L}\p{M}\p{N}\p{Pc} -]")]
    private static partial Regex NotInAnchor();

    [GeneratedRegex(@"`([^`]+)`")]
    private static partial Regex CodeInBackticks();

    // The target of a link to a section about what to ask, such as "(#what-to-ask-...)".
    [GeneratedRegex(@"\(#(what-to-ask[^)\s]*)\)")]
    private static partial Regex WhatToAskLink();

    // A link whose text starts with "What to ask", with its text and its target, such as "[What to ask ...](#...)".
    [GeneratedRegex(@"\[(What to ask[^\]]*)\]\(([^)\s]*)\)")]
    private static partial Regex WhatToAskNamedLink();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}

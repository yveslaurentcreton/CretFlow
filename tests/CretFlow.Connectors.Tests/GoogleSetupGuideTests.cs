using System.Text.RegularExpressions;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Google;

namespace CretFlow.Connectors.Tests;

// The setup guide (docs/google-setup.md, S-018) against the code that links to it and quotes it: every section the
// error catalogue and the wizard point to is a heading of the guide, its troubleshooting table lists every error value
// of the catalogue with the explanation and the action the screen shows, and the scopes, their meanings, the client
// type, the redirect URIs and the reasons for a refused public redirect are the ones the setup facts give, as are the
// refusal of a client id of another kind and the action for an account the connection cannot use (S-053). A new code,
// section or text fails here until the guide has it.
public sealed partial class GoogleSetupGuideTests
{
    private const string GuidePath = "docs/google-setup.md";

    private static readonly Lazy<string> Guide = new(() => File.ReadAllText(Path.Combine(RepositoryRoot().FullName, GuidePath)));

    // The guide's text with every run of white space as one space, so a quoted sentence may wrap.
    private static readonly Lazy<string> Prose = new(() => WhiteSpace().Replace(Guide.Value, " "));

    private static readonly GoogleAuthorizationProfile Profile = new();

    public static TheoryData<string> GuideSections() => [.. GoogleGuideSections.All];

    public static TheoryData<string> EntryNames() => [.. GoogleErrorCatalogue.Entries.Select(entry => entry.Name)];

    // A public URL for each row of the guide's redirect table, and one for each reason Google refuses a public redirect.
    public static TheoryData<string> PublicUrls() =>
        ["https://cretflow.example.com", "http://localhost:8080", "https://cretflow.home.arpa", "http://cretflow.example.com", "https://192.0.2.1"];

    [Theory]
    [MemberData(nameof(GuideSections))]
    public void Guide_EverySectionTheCodeLinksTo_IsAHeadingAnchor(string section)
    {
        // Act
        var anchors = HeadingAnchors(Guide.Value);

        // Assert
        Assert.Contains(section, anchors);
    }

    [Theory]
    [MemberData(nameof(EntryNames))]
    public void TroubleshootingTable_EveryCatalogueEntry_HasARowWithItsCodesExplanationActionAndSection(string entryName)
    {
        // Arrange
        var entry = GoogleErrorCatalogue.Entries.Single(candidate => candidate.Name == entryName);
        var codes = entry.Codes.Concat(entry.StageErrors.Select(stageError => stageError.Error)).Distinct().ToList();

        // Act: invalid_grant has a row per stage, told apart by the explanation.
        var rows = TroubleshootingRows(Guide.Value)
            .Select(row => row.Split('|', StringSplitOptions.TrimEntries)[1..^1])
            .Where(cells => codes.All(code => cells[0].Contains($"`{code}`", StringComparison.Ordinal)) && cells.Length > 1 && cells[1] == entry.Explanation)
            .ToList();

        // Assert
        var cells = Assert.Single(rows);
        Assert.Equal(4, cells.Length);
        Assert.Equal(entry.Action, cells[2]);
        Assert.EndsWith($"(#{entry.GuideSection})", cells[3], StringComparison.Ordinal);
    }

    [Fact]
    public void TroubleshootingTable_EveryCodeItLists_IsInTheCatalogue()
    {
        // Arrange
        var catalogued = GoogleErrorCatalogue.Entries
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
        var facts = Profile.GetSetupFacts(new Uri("https://cretflow.example.com"));

        // Assert
        Assert.All(
            facts.CalendarAccesses.SelectMany(access => access.Permissions),
            permission => Assert.Contains($"| `{permission.Name}` | {permission.Meaning} |", Guide.Value, StringComparison.Ordinal));
    }

    [Fact]
    public void ScopesTable_EveryCalendarAccess_HasARowWithExactlyItsScopes()
    {
        // Arrange
        var facts = Profile.GetSetupFacts(new Uri("https://cretflow.example.com"));
        var everyScope = facts.CalendarAccesses.SelectMany(access => access.Permissions).Select(permission => permission.Scope).ToHashSet(StringComparer.Ordinal);
        var lines = Guide.Value.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.StartsWith('|')).ToList();

        // Assert
        Assert.All(facts.CalendarAccesses, access =>
        {
            var scopes = access.Permissions.Select(permission => permission.Scope).ToHashSet(StringComparer.Ordinal);
            Assert.Contains(lines, line =>
            {
                var listed = CodeInBackticks().Matches(line).Select(match => match.Groups[1].Value).Where(everyScope.Contains).ToHashSet(StringComparer.Ordinal);
                return listed.SetEquals(scopes);
            });
        });
    }

    [Theory]
    [MemberData(nameof(PublicUrls))]
    public void Guide_ClientTypeAndAllowedRedirectUris_AreTheOnesTheSetupFactsShow(string publicUrl)
    {
        // Arrange
        var facts = Profile.GetSetupFacts(new Uri(publicUrl));

        // Assert
        Assert.Contains($"**{facts.ClientType}**", Prose.Value, StringComparison.Ordinal);
        Assert.All(facts.Redirects.Where(redirect => redirect.Allowed), redirect => Assert.Contains($"`{redirect.RedirectUri.AbsoluteUri}`", Prose.Value, StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(PublicUrls))]
    public void Guide_RefusedPublicRedirect_QuotesTheReasonTheWizardShows(string publicUrl)
    {
        // Arrange
        var facts = Profile.GetSetupFacts(new Uri(publicUrl));
        var publicRedirect = facts.Redirects.Single(redirect => redirect.Choice is RedirectChoice.Public);

        // Assert: an allowed redirect has no reason to quote.
        if (publicRedirect.NotAllowedReason is { } reason)
        {
            Assert.Contains($"\"{reason}\"", Prose.Value, StringComparison.Ordinal);
        }
        else
        {
            Assert.True(publicRedirect.Allowed);
        }
    }

    // S-053: the action for an account the connection cannot use is Google's own, and names no tenant; the table of
    // CretFlow's own messages gives it as the wizard shows it. The API's tests hold the message of the same row.
    [Fact]
    public void MessagesFromCretFlowItself_AnAccountTheConnectionCannotUse_HasTheActionTheWizardShows()
    {
        // Act
        var rows = RowsUnder(Guide.Value, "### Messages from CretFlow itself");

        // Assert
        Assert.Contains(rows, cells => cells.Length == 2 && cells[1] == Profile.AccountRejectedAction);
        Assert.DoesNotContain("tenant", Profile.AccountRejectedAction, StringComparison.OrdinalIgnoreCase);
    }

    // S-053: what to do when a sign-in brought no refresh token is Google's own, and names no app registration; the table
    // of CretFlow's own messages gives it as the wizard shows it. The API's tests hold the message of the same row.
    [Fact]
    public void MessagesFromCretFlowItself_NoRefreshToken_HasTheActionTheWizardShows()
    {
        // Act
        var rows = RowsUnder(Guide.Value, "### Messages from CretFlow itself");

        // Assert
        Assert.Contains(rows, cells => cells.Length == 2 && cells[1] == Profile.RefreshTokenMissingAction);
        Assert.DoesNotContain("app registration", Profile.RefreshTokenMissingAction, StringComparison.OrdinalIgnoreCase);
    }

    // S-053: what the wizard says to a client ID of another kind, as the guide quotes it under Client.
    [Fact]
    public void Guide_ClientIdThatIsNotAGoogleClientId_QuotesTheRefusalTheWizardShows()
    {
        // Arrange
        var settings = new ProviderSettings { ClientId = "000000000000-example", CalendarAccess = CalendarAccess.Created, RedirectChoice = RedirectChoice.Localhost };

        // Act
        var validation = Profile.ValidateSettings(new ProviderSettingsCandidate(settings, HasSecret: true, SecretExpiresOn: null, new Uri("https://cretflow.example.com")));

        // Assert
        var error = Assert.Single(Assert.IsType<ProviderSettingsValidation.Invalid>(validation).Errors);
        Assert.Equal(ProviderSettingsFields.ClientId, error.Field);
        Assert.Contains($"\"{error.Message}\"", Prose.Value, StringComparison.Ordinal);
    }

    // S-053: the application type, as the guide quotes the wizard's panel under Client.
    [Fact]
    public void Guide_ClientType_IsQuotedAsTheWizardShowsIt()
    {
        // Act
        var facts = Profile.GetSetupFacts(new Uri("https://cretflow.example.com"));

        // Assert
        Assert.Contains($"**: \"{facts.ClientType}\".", Prose.Value, StringComparison.Ordinal);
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

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpace();
}

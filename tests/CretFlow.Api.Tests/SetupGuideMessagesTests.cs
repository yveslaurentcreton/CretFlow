using System.Text.RegularExpressions;
using CretFlow.Api.Connections;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Google;
using CretFlow.Connectors.Microsoft365;

namespace CretFlow.Api.Tests;

// The texts of the server that the setup guides quote (S-053): CretFlow's own explanation of a refused sign-in and what
// to do about it (GetAuthorization), the refusal of an instance that is not active, and the messages of the calendar
// step. A guide quotes each as the wizard shows it, so a change on either side fails here. The texts of the message
// catalogue are held by the frontend's guide.test.ts, those of the connectors' resource files by their setup guide
// tests.
public sealed partial class SetupGuideMessagesTests
{
    private const string Microsoft365Guide = "microsoft365-setup.md";
    private const string GoogleGuide = "google-setup.md";

    // The guides write the detail of a message, which the screen shows in its place, as an ellipsis and stop there.
    private const string Detail = "…";

    // Each guide's table of CretFlow's own messages: the reason of a row, and whether the row gives the action as the
    // screen shows it. For Google the screen adds its own advice to a missing permission (leave every box ticked), and
    // the server's action for a missing refresh token names an app registration, so that guide gives its own words.
    public static TheoryData<string, string, bool> OwnMessages() => new()
    {
        { Microsoft365Guide, nameof(AuthorizationFailureReason.AccountMismatch), true },
        { Microsoft365Guide, nameof(AuthorizationFailureReason.AccountRejected), true },
        { Microsoft365Guide, nameof(AuthorizationFailureReason.DuplicateAccount), true },
        { Microsoft365Guide, nameof(AuthorizationFailureReason.ScopeMissing), true },
        { Microsoft365Guide, nameof(AuthorizationFailureReason.RefreshTokenMissing), true },
        { GoogleGuide, nameof(AuthorizationFailureReason.AccountMismatch), true },
        { GoogleGuide, nameof(AuthorizationFailureReason.DuplicateAccount), true },
        { GoogleGuide, nameof(AuthorizationFailureReason.ScopeMissing), false },
        { GoogleGuide, nameof(AuthorizationFailureReason.AccountRejected), true },
        { GoogleGuide, nameof(AuthorizationFailureReason.RefreshTokenMissing), false },
    };

    // The messages the step Calendar and the dialog Choose calendar can show. A connection with created access is the
    // only one the wizard lets create a calendar, so NotCreatedAccessTitle never reaches the screen.
    private static readonly string[] MessagesOfTheCalendarStep =
    [
        ConnectionCalendarEndpoints.TemporarilyUnavailableTitle,
        ConnectionCalendarEndpoints.RefusedTitle,
        ConnectionCalendarEndpoints.ReauthorizationRequiredTitle,
        ConnectionCalendarEndpoints.NotConnectedTitle,
        ConnectionCalendarEndpoints.InsertUnansweredTitle,
        ConnectionCalendarEndpoints.CreatedButNotStoredTitle,
        ConnectionCalendarEndpoints.CreatedButConnectionChangedTitle,
        ConnectionCalendarEndpoints.TargetChangedTitle,
    ];

    public static TheoryData<string> Guides() => [Microsoft365Guide, GoogleGuide];

    public static TheoryData<string> CalendarStepMessages() => [.. MessagesOfTheCalendarStep];

    [Theory]
    [MemberData(nameof(OwnMessages))]
    public void MessagesFromCretFlowItself_OwnRefusal_QuotesTheExplanationAndGivesTheActionAsTheScreenShowsThem(string guide, string reasonName, bool givesTheAction)
    {
        // Arrange
        var reason = Enum.Parse<AuthorizationFailureReason>(reasonName);
        IAuthorizationProfile profile = guide == GoogleGuide ? new GoogleAuthorizationProfile() : new Microsoft365AuthorizationProfile();

        // Act
        var (explanation, action) = GetAuthorization.OwnExplanation(reason, Detail, profile);
        var rows = RowsUnder(Read(guide), "### Messages from CretFlow itself");

        // Assert
        var row = Assert.Single(rows, cells => cells[0] == $"\"{UpToTheDetail(explanation)}\"");
        Assert.Equal(2, row.Length);
        if (givesTheAction)
        {
            Assert.Equal(action, row[1]);
        }
    }

    // A re-authorization with another account is refused with CretFlow's own message, which both guides quote.
    [Theory]
    [MemberData(nameof(Guides))]
    public void ReauthorizationSection_AnotherAccount_QuotesTheRefusalAsTheScreenShowsIt(string guide)
    {
        // Act
        var (explanation, _) = GetAuthorization.OwnExplanation(AuthorizationFailureReason.AccountMismatch, detail: null, profile: null);

        // Assert
        Assert.Contains($"CretFlow then refuses the sign-in with \"{explanation}\"", OnOneLine(Read(guide)), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Guides))]
    public void MessagesFromCretFlowItself_InstanceNotActive_QuotesTheTitleOfTheRefusal(string guide)
    {
        // Act
        var title = InstanceLeaseGate.Refusal().ProblemDetails.Title;
        var rows = RowsUnder(Read(guide), "### Messages from CretFlow itself");

        // Assert
        Assert.Contains(rows, cells => cells[0] == $"\"{title}\"");
    }

    [Theory]
    [MemberData(nameof(CalendarStepMessages))]
    public void MessagesOfTheCalendarStep_EveryMessageTheStepCanShow_IsQuoted(string message)
    {
        // Act
        var rows = RowsUnder(Read(GoogleGuide), "### Messages of the calendar step");

        // Assert
        Assert.Contains(rows, cells => cells[0] == $"\"{message}\"");
    }

    [Fact]
    public void MessagesOfTheCalendarStep_EveryRow_QuotesAMessageTheStepCanShow()
    {
        // Arrange
        var messages = MessagesOfTheCalendarStep.Select(message => $"\"{message}\"").ToHashSet(StringComparer.Ordinal);

        // Act
        var rows = RowsUnder(Read(GoogleGuide), "### Messages of the calendar step");

        // Assert
        Assert.NotEmpty(rows);
        Assert.All(rows, cells => Assert.Contains(cells[0], messages));
    }

    // The explanation as far as its detail, which the guides write as an ellipsis; the whole of one without a detail.
    private static string UpToTheDetail(string explanation) =>
        explanation.IndexOf(Detail, StringComparison.Ordinal) is var at and >= 0 ? explanation[..(at + Detail.Length)] : explanation;

    private static string Read(string guide) => File.ReadAllText(Path.Combine(RepositoryRoot().FullName, "docs", guide));

    private static string OnOneLine(string text) => WhiteSpace().Replace(text, " ");

    // The cells of each row of the first table under the heading, without its header and separator.
    private static List<string[]> RowsUnder(string guide, string heading)
    {
        var lines = guide.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
        var start = lines.FindIndex(line => line == heading);
        Assert.True(start >= 0, $"The guide has no heading \"{heading}\".");
        return [.. lines.Skip(start + 1)
            .SkipWhile(line => !line.StartsWith('|'))
            .TakeWhile(line => line.StartsWith('|'))
            .Skip(2)
            .Select(row => row.Split('|', StringSplitOptions.TrimEntries)[1..^1])];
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

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpace();
}

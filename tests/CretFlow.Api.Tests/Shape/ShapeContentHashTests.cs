using System.Globalization;
using CretFlow.Api.Flows.Shape;
using CretFlow.Connectors.Flows;
using static CretFlow.Api.Tests.Shape.ShapeFixtures;

namespace CretFlow.Api.Tests.Shape;

// The content hash covers what the mirror shows, not the source event (REQ-022, REQ-039), and is the same on every
// machine.
public sealed class ShapeContentHashTests
{
    // Graph gives a category change and another attendee's answer a new changeKey; neither categories nor other
    // attendees' responses reach CalendarEvent, so the changeKey is all that differs at the shape. A body is not mapped
    // below level "full", nor is the series id.
    public static TheoryData<string> UnmappedChanges() => ["changeKey", "otherAttendeesResponse", "bodyBelowFull", "seriesId"];

    [Theory]
    [MemberData(nameof(UnmappedChanges))]
    public void Shape_ChangeOfAnUnmappedProperty_GivesTheSameContentHash(string change)
    {
        // Arrange
        var before = Meeting();
        var after = change switch
        {
            "changeKey" => before with { ChangeKey = "change-0002" },
            "otherAttendeesResponse" => before with { ChangeKey = "change-0003" },
            "bodyBelowFull" => before with { ChangeKey = "change-0004", Body = new EventBody("Changed agenda", BodyContentType.Text) },
            _ => before with { SeriesId = "00000000-0000-0000-0000-000000000009" },
        };

        // Act
        var hashBefore = Mirror(before).ContentHash;
        var hashAfter = Mirror(after).ContentHash;

        // Assert
        Assert.Equal(hashBefore, hashAfter);
    }

    public static TheoryData<string> MappedChanges() =>
    [
        "movedTime", "newTitle", "acceptedInvitation", "newLocation", "newJoinUrl", "showAsFree", "private", "allDay",
        "attendeeCount", "organizer",
    ];

    [Theory]
    [MemberData(nameof(MappedChanges))]
    public void Shape_ChangeOfAMappedProperty_GivesAnotherContentHash(string change)
    {
        // Arrange
        var before = Invitation();
        var after = change switch
        {
            "movedTime" => before with { StartUtc = Start.AddHours(1), EndUtc = Start.AddHours(2) },
            "newTitle" => before with { Subject = "Fabrikam kick-off" },
            "acceptedInvitation" => before with { ResponseStatus = ResponseStatus.Accepted },
            "newLocation" => before with { LocationDisplayName = "Contoso office" },
            "newJoinUrl" => before with { JoinUrl = "https://meet.contoso.example/join/00000000-0000-0000-0000-000000000003" },
            "showAsFree" => before with { ShowAs = ShowAs.Free },
            "private" => before with { Sensitivity = Sensitivity.Private },
            "allDay" => before with { IsAllDay = true, StartUtc = Start.Date, EndUtc = Start.Date.AddDays(1) },
            "attendeeCount" => before with { AttendeeCount = 5 },
            _ => before with { OrganizerName = "Alex Example" },
        };

        // Act
        var hashBefore = Mirror(before).ContentHash;
        var hashAfter = Mirror(after).ContentHash;

        // Assert
        Assert.NotEqual(hashBefore, hashAfter);
    }

    [Fact]
    public void Shape_ChangedBodyAtFull_GivesAnotherContentHash()
    {
        // Act
        var before = Mirror(Meeting(), ShapeSettings(CalendarShapeSettings.Full)).ContentHash;
        var after = Mirror(Meeting() with { Body = new EventBody("Changed agenda", BodyContentType.Text) }, ShapeSettings(CalendarShapeSettings.Full)).ContentHash;

        // Assert
        Assert.NotEqual(before, after);
    }

    // Two marks of the same text give the same title; the hash still follows the mark, so the link's mark follows too.
    [Fact]
    public void Shape_SameTitleUnderAnotherMark_GivesAnotherContentHash()
    {
        // Arrange
        var settings = ShapeSettings(unanswered: "[?]", tentative: "[?]");

        // Act
        var unanswered = Mirror(Invitation(), settings);
        var tentative = Mirror(Invitation() with { ResponseStatus = ResponseStatus.TentativelyAccepted }, settings);

        // Assert
        Assert.Equal(unanswered.Title, tentative.Title);
        Assert.NotEqual(unanswered.ContentHash, tentative.ContentHash);
    }

    [Fact]
    public void ContentHash_EveryMappedField_ChangesTheHash()
    {
        // Arrange
        var mirror = Mirror(Invitation(), ShapeSettings(CalendarShapeSettings.Full));
        var variants = new[]
        {
            mirror with { Title = mirror.Title + "!" },
            mirror with { Start = MirrorTime.At(Start.AddTicks(1)) },
            mirror with { End = MirrorTime.On(new DateOnly(2027, 1, 12)) },
            mirror with { Transparency = Transparency.Transparent },
            mirror with { Visibility = Visibility.Private },
            mirror with { Location = null },
            mirror with { Location = "" },
            mirror with { Description = mirror.Description + "!" },
            mirror with { SourceUrl = null },
            mirror with { Reminders = ReminderMode.CalendarDefault },
            mirror with { RecordedTitle = null },
            mirror with { RecordedLocation = null },
            mirror with { ResponseState = ResponseStatus.None },
            mirror with { Mark = MirrorMark.Tentative },
        };

        // Act
        var hashes = variants.Select(MirrorContentHash.Compute).Append(MirrorContentHash.Compute(mirror)).ToList();

        // Assert
        Assert.Equal(hashes.Count, hashes.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(mirror.ContentHash, MirrorContentHash.Compute(mirror with { ContentHash = "ignored" }));
    }

    // The canonical form cannot be shifted: a field's end moved into the next field gives another hash.
    [Fact]
    public void ContentHash_TextMovedBetweenTwoFields_GivesAnotherHash()
    {
        // Arrange
        var mirror = Mirror(Meeting());

        // Act
        var first = MirrorContentHash.Compute(mirror with { Title = "ab", Location = "c" });
        var second = MirrorContentHash.Compute(mirror with { Title = "a", Location = "bc" });

        // Assert
        Assert.NotEqual(first, second);
    }

    // A pinned value: the hash is stored with the link, so it must not change between machines, cultures or releases
    // without a reason. Change it only together with a note that every mirror is written once more.
    [Fact]
    public void Shape_FixedEvent_GivesThePinnedContentHashUnderAnyCulture()
    {
        // Arrange
        var original = CultureInfo.CurrentCulture;
        var hashes = new List<string>();

        try
        {
            foreach (var culture in new[] { "en-US", "tr-TR", "ar-SA", "th-TH", "nl-BE" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);

                // Act
                hashes.Add(Mirror(Invitation(), ShapeSettings(CalendarShapeSettings.Full)).ContentHash);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }

        // Assert
        Assert.All(hashes, hash => Assert.Equal(PinnedHash, hash));
        Assert.Matches("^[0-9a-f]{64}$", PinnedHash);
    }

    private const string PinnedHash = "b9b4cc7423e5067bad759b5bac0c0b3c98e75e123cdad50e648ad6810d794056";
}

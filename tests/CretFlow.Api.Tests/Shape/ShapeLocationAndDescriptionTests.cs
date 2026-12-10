using CretFlow.Api.Flows.Shape;
using CretFlow.Connectors.Flows;
using static CretFlow.Api.Tests.Shape.ShapeFixtures;

namespace CretFlow.Api.Tests.Shape;

// Free/busy, location, links and description (REQ-034), and what a mirror never carries (REQ-035).
public sealed class ShapeLocationAndDescriptionTests
{
    [Fact]
    public void Shape_TeamsMeetingWithoutLocation_JoinUrlIsTheLocationAndTheDescriptionsFirstLine()
    {
        // Act
        var mirror = Mirror(Meeting() with { LocationDisplayName = " " });

        // Assert
        Assert.Equal(JoinUrl, mirror.Location);
        Assert.Equal(JoinUrl, mirror.Description!.Split('\n')[0]);
        Assert.Null(mirror.RecordedLocation);
    }

    [Fact]
    public void Shape_MeetingWithLocationAndJoinUrl_DescriptionIsJoinLinkOrganizerAttendeesAndOutlookLinkInThatOrder()
    {
        // Act
        var mirror = Mirror(Meeting());

        // Assert
        Assert.Equal(Location, mirror.Location);
        Assert.Equal([JoinUrl, "Organizer: Robin Sample", "4 attendees", "Open in Outlook: " + OutlookLink], mirror.Description!.Split('\n'));
        Assert.Equal(OutlookLink, mirror.SourceUrl);
    }

    [Fact]
    public void Shape_MeetingWithoutLocationOrJoinUrl_HasNoLocation()
    {
        // Act
        var mirror = Mirror(Meeting() with { LocationDisplayName = null, JoinUrl = null });

        // Assert
        Assert.Null(mirror.Location);
        Assert.Null(mirror.RecordedLocation);
    }

    [Theory]
    [InlineData(ShowAs.Free, Transparency.Transparent)]
    [InlineData(ShowAs.WorkingElsewhere, Transparency.Transparent)]
    [InlineData(ShowAs.Tentative, Transparency.Opaque)]
    [InlineData(ShowAs.Busy, Transparency.Opaque)]
    [InlineData(ShowAs.Oof, Transparency.Opaque)]
    [InlineData(ShowAs.Unknown, Transparency.Opaque)]
    public void Shape_ShowAs_GivesTheTransparency(ShowAs showAs, Transparency expected)
    {
        // Act
        var mirror = Mirror(Meeting() with { ShowAs = showAs });

        // Assert
        Assert.Equal(expected, mirror.Transparency);
    }

    [Fact]
    public void Shape_FullWithABodyOf20000Characters_DescriptionIsAtMost8000CharactersEndingWithTheNote()
    {
        // Arrange
        var body = string.Concat(Enumerable.Repeat("Contoso planning notes, line of forty. \n", 500));
        Assert.Equal(20_000, body.Length);

        // Act
        var mirror = Mirror(Meeting() with { Body = new EventBody(body, BodyContentType.Text) }, ShapeSettings(CalendarShapeSettings.Full));

        // Assert
        Assert.True(mirror.Description!.Length <= 8_000, $"Length {mirror.Description.Length}");
        Assert.EndsWith("\n(shortened by CretFlow)", mirror.Description, StringComparison.Ordinal);
        Assert.StartsWith(JoinUrl + "\n", mirror.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Shape_FullWithAnHtmlBodyOf20000Characters_DescriptionIsAtMost8000CharactersEndingWithTheNote()
    {
        // Arrange
        var body = "<div>" + string.Concat(Enumerable.Repeat("<p>Fabrikam &amp; Contoso</p>", 700)) + "</div>";

        // Act
        var mirror = Mirror(Meeting() with { Body = new EventBody(body, BodyContentType.Html) }, ShapeSettings(CalendarShapeSettings.Full));

        // Assert
        Assert.True(mirror.Description!.Length <= 8_000);
        Assert.EndsWith("\n(shortened by CretFlow)", mirror.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Shape_SourceKeyWithCharactersThatAnAddressEscapes_OutlookLinkCarriesItUrlEncoded()
    {
        // Arrange
        const string key = "AAMkAD0000/0000+0000=";

        // Act
        var mirror = Mirror(Meeting() with { SourceKey = key });

        // Assert
        Assert.Equal("https://outlook.office365.com/calendar/item/AAMkAD0000%2F0000%2B0000%3D", mirror.SourceUrl);
        Assert.EndsWith("Open in Outlook: " + mirror.SourceUrl, mirror.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Shape_DefaultSettings_GiveNoRemindersAndTheMirrorHasNoAttendees()
    {
        // Act
        var mirror = Mirror(Meeting() with { AttendeeCount = 10 });

        // Assert
        Assert.Equal(ReminderMode.None, mirror.Reminders);
        Assert.DoesNotContain(typeof(MirrorEvent).GetProperties(), property => property.Name.Contains("Attendee", StringComparison.OrdinalIgnoreCase));
    }
}

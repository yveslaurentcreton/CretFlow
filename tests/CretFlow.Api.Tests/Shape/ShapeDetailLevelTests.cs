using CretFlow.Api.Flows.Shape;
using CretFlow.Connectors.Flows;
using static CretFlow.Api.Tests.Shape.ShapeFixtures;

namespace CretFlow.Api.Tests.Shape;

// The detail levels (REQ-032) and the recordable fields a run item may keep (REQ-049, REQ-058).
public sealed class ShapeDetailLevelTests
{
    [Theory]
    [InlineData(BodyContentType.Text)]
    [InlineData(BodyContentType.Html)]
    public void Shape_DefaultLevel_CarriesNoBody(BodyContentType contentType)
    {
        // Act
        var mirror = Mirror(Meeting() with { Body = new EventBody(BodyText, contentType) });

        // Assert
        Assert.DoesNotContain(Texts(mirror), text => text.Contains("Agenda", StringComparison.Ordinal));
        Assert.Equal(
            string.Join('\n', JoinUrl, "Organizer: " + Organizer, "4 attendees", "Open in Outlook: " + OutlookLink),
            mirror.Description);
    }

    [Theory]
    [InlineData("accepted", "Busy")]
    [InlineData("unanswered", "[?] Busy")]
    [InlineData("tentative", "[~] Busy")]
    public void Shape_BusyOnly_TitleIsBusyWithItsMarkAndNoContentReachesTheMirrorOrTheRecordedFields(string responseCase, string expectedTitle)
    {
        // Arrange
        var source = responseCase switch
        {
            "accepted" => Meeting(),
            "unanswered" => Invitation(),
            _ => Meeting() with { ResponseStatus = ResponseStatus.TentativelyAccepted },
        };

        // Act
        var mirror = Mirror(source, ShapeSettings(CalendarShapeSettings.BusyOnly));

        // Assert
        Assert.Equal(expectedTitle, mirror.Title);
        Assert.Null(mirror.Location);
        Assert.Equal("Open in Outlook: " + OutlookLink, mirror.Description);
        Assert.Equal(OutlookLink, mirror.SourceUrl);
        Assert.Null(mirror.RecordedTitle);
        Assert.Null(mirror.RecordedLocation);
        foreach (var content in new[] { "Contoso", "Fabrikam", Organizer, "meet.contoso.example", "attendees", "Agenda" })
        {
            Assert.DoesNotContain(Texts(mirror), text => text.Contains(content, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Shape_FullWithAnHtmlBody_DescriptionEndsWithReadableTextWithoutTags()
    {
        // Arrange
        const string html = """
            <html><head><style>p { margin: 0; }</style></head><body>
            <p>Agenda for <b>Contoso</b> &amp; Fabrikam:</p>
            <ul><li>Budget</li><li>Planning</li></ul>
            <p>Notes: <a href="https://contoso.example/notes">shared notes</a></p>
            </body></html>
            """;

        // Act
        var mirror = Mirror(Meeting() with { Body = new EventBody(html, BodyContentType.Html) }, ShapeSettings(CalendarShapeSettings.Full));

        // Assert
        Assert.EndsWith(
            "Open in Outlook: " + OutlookLink + "\n\nAgenda for Contoso & Fabrikam:\n- Budget\n- Planning\nNotes: shared notes (https://contoso.example/notes)",
            mirror.Description,
            StringComparison.Ordinal);
        Assert.DoesNotContain('<', mirror.Description!);
        Assert.DoesNotContain("margin", mirror.Description!, StringComparison.Ordinal);
    }

    [Fact]
    public void Shape_FullWithATextBody_DescriptionEndsWithTheBody()
    {
        // Act
        var mirror = Mirror(Meeting() with { Body = new EventBody("Line one\r\nLine two", BodyContentType.Text) }, ShapeSettings(CalendarShapeSettings.Full));

        // Assert
        Assert.EndsWith(OutlookLink + "\n\nLine one\nLine two", mirror.Description, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" \r\n ")]
    public void Shape_FullWithoutABody_DescriptionEndsWithTheOutlookLink(string? body)
    {
        // Act
        var mirror = Mirror(Meeting() with { Body = body is null ? null : new EventBody(body, BodyContentType.Text) }, ShapeSettings(CalendarShapeSettings.Full));

        // Assert
        Assert.EndsWith("Open in Outlook: " + OutlookLink, mirror.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Shape_HideAttendees_WritesNoAttendeeSummary()
    {
        // Act
        var mirror = Mirror(Meeting() with { HideAttendees = true }, ShapeSettings(CalendarShapeSettings.Full));

        // Assert
        Assert.DoesNotContain("attendee", mirror.Description!, StringComparison.Ordinal);
        Assert.Contains("Organizer: " + Organizer, mirror.Description!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, "1 attendee")]
    [InlineData(12, "12 attendees")]
    public void Shape_Attendees_SummaryGivesTheirNumber(int count, string expected)
    {
        // Act
        var mirror = Mirror(Meeting() with { AttendeeCount = count });

        // Assert
        Assert.Contains("\n" + expected + "\n", mirror.Description!, StringComparison.Ordinal);
    }

    [Fact]
    public void Shape_AppointmentWithoutJoinLinkOrganizerOrAttendees_DescriptionIsTheOutlookLinkOnly()
    {
        // Act
        var mirror = Mirror(OwnMeeting() with { JoinUrl = null, OrganizerName = null, AttendeeCount = 0 });

        // Assert
        Assert.Equal("Open in Outlook: " + OutlookLink, mirror.Description);
    }

    [Theory]
    [InlineData(CalendarShapeSettings.TitleTimeLocation)]
    [InlineData(CalendarShapeSettings.Full)]
    public void Shape_TitleTimeLocationOrFull_RecordsTheSubjectWithoutItsMarkAndTheLocation(string detailLevel)
    {
        // Act
        var mirror = Mirror(Invitation(), ShapeSettings(detailLevel));

        // Assert
        Assert.Equal(Subject, mirror.RecordedTitle);
        Assert.Equal(Location, mirror.RecordedLocation);
        Assert.Equal(Location, mirror.Location);
        Assert.Equal(ResponseStatus.NotResponded, mirror.ResponseState);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \t ")]
    public void Shape_EmptySubject_TitleIsNoTitle(string? subject)
    {
        // Act
        var mirror = Mirror(Invitation() with { Subject = subject });

        // Assert
        Assert.Equal("[?] (no title)", mirror.Title);
        Assert.Equal("(no title)", mirror.RecordedTitle);
    }
}

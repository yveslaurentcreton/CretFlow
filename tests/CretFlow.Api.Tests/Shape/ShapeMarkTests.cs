using CretFlow.Api.Flows.Shape;
using CretFlow.Connectors.Flows;
using static CretFlow.Api.Tests.Shape.ShapeFixtures;

namespace CretFlow.Api.Tests.Shape;

// The response marks and the filters for declined and cancelled events (REQ-029, REQ-030), and the Mark that the run
// stores on the link, which must name the mark the title starts with.
public sealed class ShapeMarkTests
{
    [Fact]
    public void Shape_NotRespondedInvitationWithResponseRequested_TitleIsTheUnansweredMarkAndTheSubject()
    {
        // Act
        var mirror = Mirror(Invitation());

        // Assert
        Assert.Equal("[?] " + Subject, mirror.Title);
        Assert.Equal(MirrorMark.Unanswered, mirror.Mark);
    }

    [Fact]
    public void Shape_NoResponseWithResponseRequested_TitleCarriesTheUnansweredMark()
    {
        // Act
        var mirror = Mirror(Invitation() with { ResponseStatus = ResponseStatus.None });

        // Assert
        Assert.Equal("[?] " + Subject, mirror.Title);
    }

    [Fact]
    public void Shape_AppointmentTheOwnerOrganized_TitleHasNoMark()
    {
        // Act
        var mirror = Mirror(OwnMeeting());

        // Assert
        Assert.Equal(Subject, mirror.Title);
    }

    [Theory]
    [InlineData(ResponseStatus.None)]
    [InlineData(ResponseStatus.NotResponded)]
    public void Shape_UnansweredResponseButTheOwnerIsOrganizer_TitleHasNoMark(ResponseStatus response)
    {
        // Act
        var mirror = Mirror(OwnMeeting() with { ResponseStatus = response });

        // Assert
        Assert.Equal(Subject, mirror.Title);
    }

    [Fact]
    public void Shape_InvitationWithoutResponseRequested_TitleHasNoMark()
    {
        // Act
        var mirror = Mirror(Invitation() with { ResponseRequested = false });

        // Assert
        Assert.Equal(Subject, mirror.Title);
    }

    [Fact]
    public void Shape_UnansweredMarkSetToParentheses_TitleUsesThatMark()
    {
        // Act
        var mirror = Mirror(Invitation(), ShapeSettings(unanswered: "(?)"));

        // Assert
        Assert.Equal("(?) " + Subject, mirror.Title);
    }

    [Fact]
    public void Shape_TentativelyAcceptedMeeting_TitleIsTheTentativeMarkAndTheSubject()
    {
        // Act
        var mirror = Mirror(Meeting() with { ResponseStatus = ResponseStatus.TentativelyAccepted });

        // Assert
        Assert.Equal("[~] " + Subject, mirror.Title);
    }

    [Fact]
    public void Shape_DeclinedMeeting_IsFilteredOutAsDeclined()
    {
        // Act
        var result = ShapeOf(Meeting() with { ResponseStatus = ResponseStatus.Declined });

        // Assert
        Assert.Equal(new FilteredOut(FilterReason.Declined), result);
    }

    [Fact]
    public void Shape_DeclinedMeetingWithMirrorDeclined_TitleIsTheDeclinedMarkAndTheSubject()
    {
        // Act
        var mirror = Mirror(Meeting() with { ResponseStatus = ResponseStatus.Declined }, ShapeSettings(mirrorDeclined: true));

        // Assert
        Assert.Equal("[x] " + Subject, mirror.Title);
        Assert.Equal(ResponseStatus.Declined, mirror.ResponseState);
    }

    [Theory]
    [InlineData(ResponseStatus.Accepted)]
    [InlineData(ResponseStatus.Declined)]
    public void Shape_CancelledEvent_IsFilteredOutAsCancelled(ResponseStatus response)
    {
        // Act
        var result = ShapeOf(Meeting() with { IsCancelled = true, ResponseStatus = response }, ShapeSettings(mirrorDeclined: true));

        // Assert
        Assert.Equal(new FilteredOut(FilterReason.Cancelled), result);
    }

    public static TheoryData<string, MirrorMark, string> ResponseCases()
    {
        var data = new TheoryData<string, MirrorMark, string>();
        foreach (var level in new[] { CalendarShapeSettings.TitleTimeLocation, CalendarShapeSettings.BusyOnly, CalendarShapeSettings.Full })
        {
            data.Add("notResponded", MirrorMark.Unanswered, level);
            data.Add("none", MirrorMark.Unanswered, level);
            data.Add("organizer", MirrorMark.None, level);
            data.Add("noResponseRequested", MirrorMark.None, level);
            data.Add("accepted", MirrorMark.None, level);
            data.Add("tentativelyAccepted", MirrorMark.Tentative, level);
            data.Add("declinedMirrored", MirrorMark.Declined, level);
        }

        return data;
    }

    // Each case of REQ-029 and REQ-030, with the default and with configured marks, at every level: the title starts
    // with the mark Mark names and with no other, and the title carries no mark when Mark is None.
    [Theory]
    [MemberData(nameof(ResponseCases))]
    public void Shape_EachResponseCase_MarkNamesTheMarkTheTitleStartsWith(string responseCase, MirrorMark expected, string detailLevel)
    {
        // Arrange
        var source = responseCase switch
        {
            "notResponded" => Invitation(),
            "none" => Invitation() with { ResponseStatus = ResponseStatus.None },
            "organizer" => OwnMeeting(),
            "noResponseRequested" => Invitation() with { ResponseRequested = false },
            "accepted" => Meeting(),
            "tentativelyAccepted" => Meeting() with { ResponseStatus = ResponseStatus.TentativelyAccepted },
            _ => Meeting() with { ResponseStatus = ResponseStatus.Declined },
        };
        var marks = new Dictionary<MirrorMark, string>[]
        {
            new() { [MirrorMark.Unanswered] = "[?]", [MirrorMark.Tentative] = "[~]", [MirrorMark.Declined] = "[x]" },
            new() { [MirrorMark.Unanswered] = "(?)", [MirrorMark.Tentative] = "~~", [MirrorMark.Declined] = "NO" },
        };

        foreach (var set in marks)
        {
            var settings = ShapeSettings(detailLevel, set[MirrorMark.Unanswered], set[MirrorMark.Tentative], set[MirrorMark.Declined], mirrorDeclined: true);

            // Act
            var mirror = Mirror(source, settings);

            // Assert
            Assert.Equal(expected, mirror.Mark);
            var text = detailLevel == CalendarShapeSettings.BusyOnly ? MirrorShaping.BusyTitle : Subject;
            Assert.Equal(expected == MirrorMark.None ? text : set[expected] + " " + text, mirror.Title);
        }
    }
}

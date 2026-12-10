using CretFlow.Api.Flows.Shape;
using CretFlow.Connectors.Flows;
using static CretFlow.Api.Tests.Shape.ShapeFixtures;

namespace CretFlow.Api.Tests.Shape;

// Private and confidential appointments (REQ-031, the mapping half).
public sealed class ShapePrivateTests
{
    private static CalendarEvent Doctor() => OwnMeeting() with
    {
        Subject = "Doctor",
        Sensitivity = Sensitivity.Private,
        StartUtc = new DateTime(2027, 1, 12, 9, 0, 0, DateTimeKind.Utc),
        EndUtc = new DateTime(2027, 1, 12, 10, 0, 0, DateTimeKind.Utc),
        LocationDisplayName = "Northwind Traders clinic",
        Body = new EventBody("Bring the referral letter", BodyContentType.Text),
    };

    [Theory]
    [InlineData(CalendarShapeSettings.TitleTimeLocation)]
    [InlineData(CalendarShapeSettings.Full)]
    public void Shape_PrivateDoctorAppointment_IsAPrivateAppointmentAtTheSameTimeWithoutDetails(string detailLevel)
    {
        // Act
        var mirror = Mirror(Doctor(), ShapeSettings(detailLevel));

        // Assert
        Assert.Equal("Private appointment", mirror.Title);
        Assert.Equal(new DateTime(2027, 1, 12, 9, 0, 0, DateTimeKind.Utc), mirror.Start.Utc);
        Assert.Equal(new DateTime(2027, 1, 12, 10, 0, 0, DateTimeKind.Utc), mirror.End.Utc);
        Assert.Null(mirror.Location);
        Assert.Null(mirror.Description);
        Assert.Equal(Visibility.Private, mirror.Visibility);
        Assert.Equal("Private appointment", mirror.RecordedTitle);
        Assert.Null(mirror.RecordedLocation);
        Assert.DoesNotContain(Texts(mirror), text => text.Contains("Doctor", StringComparison.Ordinal) || text.Contains("Northwind", StringComparison.Ordinal) || text.Contains("referral", StringComparison.Ordinal));
    }

    [Fact]
    public void Shape_ConfidentialMeeting_IsMaskedInTheSameWay()
    {
        // Act
        var mirror = Mirror(Meeting() with { Sensitivity = Sensitivity.Confidential });

        // Assert
        Assert.Equal("Private appointment", mirror.Title);
        Assert.Null(mirror.Location);
        Assert.Null(mirror.Description);
        Assert.Equal(Visibility.Private, mirror.Visibility);
        Assert.Equal(Transparency.Opaque, mirror.Transparency);
        Assert.Equal(MirrorTime.At(Start), mirror.Start);
    }

    [Fact]
    public void Shape_MaskedInvitation_KeepsItsResponseMark()
    {
        // Act
        var mirror = Mirror(Invitation() with { Sensitivity = Sensitivity.Private });

        // Assert
        Assert.Equal("[?] Private appointment", mirror.Title);
        Assert.Equal(MirrorMark.Unanswered, mirror.Mark);
    }

    [Fact]
    public void Shape_PersonalAppointment_IsMirroredLikeANormalOne()
    {
        // Arrange
        var normal = Mirror(Meeting());

        // Act
        var personal = Mirror(Meeting() with { Sensitivity = Sensitivity.Personal });

        // Assert
        Assert.Equal(normal, personal);
        Assert.Equal(Visibility.Default, personal.Visibility);
    }

    [Theory]
    [InlineData(Sensitivity.Private)]
    [InlineData(Sensitivity.Confidential)]
    public void Shape_PrivateOrConfidentialWithSkip_IsFilteredOutAsPrivate(Sensitivity sensitivity)
    {
        // Act
        var result = ShapeOf(Meeting() with { Sensitivity = sensitivity }, ShapeSettings(privateAppointments: CalendarShapeSettings.Skip));

        // Assert
        Assert.Equal(new FilteredOut(FilterReason.Private), result);
    }

    [Theory]
    [InlineData(Sensitivity.Normal)]
    [InlineData(Sensitivity.Personal)]
    public void Shape_NormalOrPersonalWithSkip_IsMirrored(Sensitivity sensitivity)
    {
        // Act
        var result = ShapeOf(Meeting() with { Sensitivity = sensitivity }, ShapeSettings(privateAppointments: CalendarShapeSettings.Skip));

        // Assert
        Assert.IsType<MirrorEvent>(result);
    }

    // Busy only titles every mirror "Busy"; a masked appointment keeps the stricter rest of its masking.
    [Fact]
    public void Shape_PrivateAppointmentAtBusyOnly_IsBusyWithoutDescriptionAndPrivate()
    {
        // Act
        var mirror = Mirror(Doctor(), ShapeSettings(CalendarShapeSettings.BusyOnly));

        // Assert
        Assert.Equal("Busy", mirror.Title);
        Assert.Null(mirror.Description);
        Assert.Null(mirror.Location);
        Assert.Null(mirror.RecordedTitle);
        Assert.Equal(Visibility.Private, mirror.Visibility);
    }
}

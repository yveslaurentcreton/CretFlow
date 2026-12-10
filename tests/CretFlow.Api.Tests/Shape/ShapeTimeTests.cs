using CretFlow.Api.Flows.Shape;
using CretFlow.Connectors.Flows;
using static CretFlow.Api.Tests.Shape.ShapeFixtures;

namespace CretFlow.Api.Tests.Shape;

// Times and all-day events (REQ-033). The source gives UTC; no test reads a time zone of the machine.
public sealed class ShapeTimeTests
{
    // Monday 11 January 2027 to Wednesday 13 January 2027 inclusive; Graph's end is the next midnight, Thursday.
    private static readonly DateOnly Monday = new(2027, 1, 11);

    [Fact]
    public void Shape_MeetingAt0900RomanceStandardTimeTheDayAfterTheChangeToSummerTime_KeepsItsInstant()
    {
        // Arrange: summer time starts on Sunday 28 March 2027, so 09:00 on Monday 29 March is 07:00 UTC.
        var start = new DateTime(2027, 3, 29, 7, 0, 0, DateTimeKind.Utc);

        // Act
        var mirror = Mirror(Meeting() with { StartUtc = start, EndUtc = start.AddMinutes(30) });

        // Assert
        Assert.False(mirror.Start.IsDate);
        Assert.Equal(start, mirror.Start.Utc);
        Assert.Equal(DateTimeKind.Utc, mirror.Start.Utc!.Value.Kind);
        Assert.Equal(start.AddMinutes(30), mirror.End.Utc);
    }

    [Fact]
    public void Shape_AllDayEventFromMondayToWednesday_StartsMondayAndEndsThursday()
    {
        // Act
        var mirror = Mirror(AllDay(Monday, days: 3, offsetHours: 0));

        // Assert
        Assert.Equal(MirrorTime.On(Monday), mirror.Start);
        Assert.Equal(MirrorTime.On(new DateOnly(2027, 1, 14)), mirror.End);
        Assert.Equal(DayOfWeek.Monday, mirror.Start.Date!.Value.DayOfWeek);
        Assert.Equal(DayOfWeek.Thursday, mirror.End.Date!.Value.DayOfWeek);
    }

    [Fact]
    public void Shape_OneDayAllDayEvent_CoversExactlyThatDay()
    {
        // Act
        var mirror = Mirror(AllDay(Monday, days: 1, offsetHours: 0));

        // Assert
        Assert.Equal(MirrorTime.On(Monday), mirror.Start);
        Assert.Equal(MirrorTime.On(Monday.AddDays(1)), mirror.End);
    }

    // The documentation does not say whether Graph gives an all-day event's midnight in UTC or the mailbox zone's
    // midnight converted to UTC; the nearest UTC midnight gives the same dates either way.
    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    [InlineData(-5)]
    [InlineData(1)]
    [InlineData(9)]
    [InlineData(12)]
    public void Shape_AllDayEventAtTheZonesMidnight_GivesTheSameDatesAsAtMidnightUtc(int offsetHours)
    {
        // Act
        var mirror = Mirror(AllDay(Monday, days: 3, offsetHours));

        // Assert
        Assert.Equal(MirrorTime.On(Monday), mirror.Start);
        Assert.Equal(MirrorTime.On(new DateOnly(2027, 1, 14)), mirror.End);
    }

    [Theory]
    [InlineData("2027-01-11T00:00:00", "2027-01-11")]
    [InlineData("2027-01-11T11:59:59", "2027-01-11")]
    [InlineData("2027-01-11T12:00:00", "2027-01-12")]
    [InlineData("2027-01-10T12:00:00", "2027-01-11")]
    [InlineData("2027-01-10T23:00:00", "2027-01-11")]
    [InlineData("2027-12-31T13:00:00", "2028-01-01")]
    public void AllDayDate_GivenTime_IsTheDateOfTheNearestUtcMidnightWithNoonGoingForward(string time, string expected)
    {
        // Arrange
        var utc = DateTime.SpecifyKind(DateTime.Parse(time, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);

        // Act
        var date = MirrorShaping.AllDayDate(utc);

        // Assert
        Assert.Equal(DateOnly.ParseExact(expected, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), date);
    }

    [Fact]
    public void Shape_AllDayEventWhoseEndRoundsToItsStart_CoversOneDay()
    {
        // Arrange
        var source = Meeting() with { IsAllDay = true, StartUtc = Monday.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), EndUtc = Monday.ToDateTime(new TimeOnly(3, 0), DateTimeKind.Utc) };

        // Act
        var mirror = Mirror(source);

        // Assert
        Assert.Equal(MirrorTime.On(Monday), mirror.Start);
        Assert.Equal(MirrorTime.On(Monday.AddDays(1)), mirror.End);
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public void Shape_TimeWithoutTheUtcKind_IsReadAsUtcOnAnyMachine(DateTimeKind kind)
    {
        // Arrange
        var start = DateTime.SpecifyKind(Start, kind);

        // Act
        var mirror = Mirror(Meeting() with { StartUtc = start, EndUtc = start.AddHours(1) });

        // Assert
        Assert.Equal(MirrorTime.At(Start), mirror.Start);
        Assert.Equal(MirrorTime.At(Start.AddHours(1)), mirror.End);
    }

    private static CalendarEvent AllDay(DateOnly first, int days, int offsetHours)
    {
        var start = first.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-offsetHours);
        return Meeting() with { IsAllDay = true, StartUtc = start, EndUtc = start.AddDays(days) };
    }
}

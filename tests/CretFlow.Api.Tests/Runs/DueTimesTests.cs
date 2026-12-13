using System.Text.Json;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;

namespace CretFlow.Api.Tests.Runs;

// The next due time is the interval with up to 25 percent jitter either way, the next re-baseline 24 hours with up to 2
// hours either way, both from when the run ends (REQ-043, REQ-025).
public sealed class DueTimesTests
{
    private static readonly DateTime End = new(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(0.0, 90)]
    [InlineData(0.5, 120)]
    [InlineData(0.75, 135)]
    public void Next_TwoMinuteInterval_IsTheIntervalWithItsJitter(double drawn, int seconds)
    {
        // Act
        var next = DueTimes.Next(End, TimeSpan.FromMinutes(2), new Drawn(drawn));

        // Assert
        Assert.Equal(End.AddSeconds(seconds), next);
    }

    [Fact]
    public void Next_HighestDraw_StaysBelowOneAndAQuarterIntervals()
    {
        // Act
        var next = DueTimes.Next(End, TimeSpan.FromMinutes(2), new Drawn(Math.BitDecrement(1.0)));

        // Assert
        Assert.InRange(next - End, TimeSpan.FromSeconds(149.999), TimeSpan.FromSeconds(150));
    }

    [Theory]
    [InlineData(0.0, 22)]
    [InlineData(0.5, 24)]
    [InlineData(0.75, 25)]
    public void NextRebaseline_IsADayWithUpToTwoHoursEitherWay(double drawn, int hours)
    {
        // Act
        var next = DueTimes.NextRebaseline(End, new Drawn(drawn));

        // Assert
        Assert.Equal(End.AddHours(hours), next);
    }

    [Fact]
    public void IntervalOf_DefinitionWhoseTriggerHasAnInterval_IsThatInterval()
    {
        // Arrange
        var definition = FlowDefinition.FromJson(RunWorld.Definition(new() { ["intervalMinutes"] = 15 }).ToJsonString());

        // Act
        var interval = DueTimes.IntervalOf(() => definition);

        // Assert
        Assert.Equal(TimeSpan.FromMinutes(15), interval);
    }

    [Fact]
    public void IntervalOf_DefinitionWithoutAnInterval_IsTwoMinutes()
    {
        // Arrange
        var definition = FlowDefinition.FromJson(RunWorld.Definition().ToJsonString());

        // Act
        var interval = DueTimes.IntervalOf(() => definition);

        // Assert
        Assert.Equal(TimeSpan.FromMinutes(2), interval);
    }

    [Fact]
    public void IntervalOf_DefinitionThatDoesNotRead_IsTwoMinutes()
    {
        // Act
        var interval = DueTimes.IntervalOf(() => throw new JsonException("Not a definition."));

        // Assert
        Assert.Equal(TimeSpan.FromMinutes(2), interval);
    }

    // A random source that always draws the same value.
    private sealed class Drawn(double value) : Random
    {
        public override double NextDouble() => value;
    }
}

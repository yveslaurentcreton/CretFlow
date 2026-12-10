using CretFlow.Connectors.Google.Events;

namespace CretFlow.Connectors.Tests;

// REQ-036: Google drops a key over 44 characters and truncates a value over 1,024 without a word, which would leave a
// mirror CretFlow no longer recognizes as its own.
public sealed class MirrorTagsTests
{
    private static readonly Guid FlowId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    [Fact]
    public void Validate_KeyOf44AndValueOf1024Characters_IsAccepted()
    {
        // Arrange
        var tags = new Dictionary<string, string> { [new string('k', 44)] = new string('v', 1024) };

        // Act
        var refusal = Record.Exception(() => MirrorTags.Validate(tags));

        // Assert
        Assert.Null(refusal);
    }

    [Fact]
    public void Validate_KeyOver44Characters_IsRefused()
    {
        // Arrange
        var tags = new Dictionary<string, string> { [new string('k', 45)] = "synthetic-value" };

        // Act
        var refusal = Record.Exception(() => MirrorTags.Validate(tags));

        // Assert
        Assert.IsType<ArgumentException>(refusal);
    }

    [Fact]
    public void Validate_ValueOver1024Characters_IsRefused()
    {
        // Arrange
        var tags = new Dictionary<string, string> { [MirrorTags.FlowKey] = new string('v', 1025) };

        // Act
        var refusal = Record.Exception(() => MirrorTags.Validate(tags));

        // Assert
        Assert.IsType<ArgumentException>(refusal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("cf=flow")]
    public void Validate_KeyThatCannotBeFiltered_IsRefused(string key)
    {
        // Arrange
        var tags = new Dictionary<string, string> { [key] = "synthetic-value" };

        // Act
        var refusal = Record.Exception(() => MirrorTags.Validate(tags));

        // Assert
        Assert.IsType<ArgumentException>(refusal);
    }

    [Fact]
    public void ForMirror_FlowAndSource_AreTheFlowIdAndTheSourceHash()
    {
        // Act
        var tags = MirrorTags.ForMirror(FlowId, "synthetic-event-1");

        // Assert
        Assert.Equal(2, tags.Count);
        Assert.Equal("00000000-0000-0000-0000-000000000001", tags["cf.flow"]);
        Assert.Equal("h60i95e4k7id2upqc5bvag9l341gsfqubi4h0tedd59ltnceim90", tags["cf.src"]);
        MirrorTags.Validate(tags);
    }

    [Fact]
    public void ForMarker_Flow_CarriesTheMarkerTagInsteadOfASource()
    {
        // Act
        var tags = MirrorTags.ForMarker(FlowId);

        // Assert
        Assert.Equal(2, tags.Count);
        Assert.Equal("00000000-0000-0000-0000-000000000001", tags["cf.flow"]);
        Assert.Equal("00000000-0000-0000-0000-000000000001", tags["cf.marker"]);
        Assert.False(tags.ContainsKey("cf.src"));
    }

    [Fact]
    public void SourceHash_SourceKey_Is52CharactersAndNeverTheKeyItself()
    {
        // Act
        var hash = MirrorTags.SourceHash("AAMk/synthetic+event==");

        // Assert
        Assert.Equal("8ar1dkvmqhkkpqd8d758fdlnvc58lq971uick53n0nu8pken4dl0", hash);
    }

    [Fact]
    public void FlowFilter_Flow_IsTheKeyAndTheFlowId()
    {
        // Act
        var filter = MirrorTags.FlowFilter(FlowId);

        // Assert
        Assert.Equal("cf.flow=00000000-0000-0000-0000-000000000001", filter);
    }

    [Fact]
    public void GoogleEventBody_TagsOverTheLimits_CannotBeMade()
    {
        // Act
        var refusal = Record.Exception(() => new GoogleEventBody
        {
            Id = MirrorEventId.For(FlowId, "synthetic-event-1", 0),
            Title = "Contoso review",
            Start = GoogleEventTime.OnDate(new DateOnly(2026, 12, 14)),
            End = GoogleEventTime.OnDate(new DateOnly(2026, 12, 15)),
            Tags = new Dictionary<string, string> { [new string('k', 45)] = "synthetic-value" },
        });

        // Assert
        Assert.IsType<ArgumentException>(refusal);
    }
}

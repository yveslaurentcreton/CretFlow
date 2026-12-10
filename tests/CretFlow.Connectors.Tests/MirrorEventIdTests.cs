using CretFlow.Connectors.Google.Events;

namespace CretFlow.Connectors.Tests;

// REQ-040: the id of a mirror never changes between releases. The expected ids below were computed once, independently
// of this code, and must never be edited: a change here duplicates every mirror on every owner's calendar.
public sealed class MirrorEventIdTests
{
    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000001", "synthetic-event-1", 0, "5urlbhvpvadmddt6e4jltiopfurr85vd93ae7utjtsog0t1mqis0")]
    [InlineData("00000000-0000-0000-0000-000000000001", "synthetic-event-1", 1, "kqt9th73kli1eusmuk55841n9oho3se5v8dii32vg43momig9n40")]
    [InlineData("00000000-0000-0000-0000-000000000002", "synthetic-event-1", 0, "0486a31m4gsn0h92v96psormbjhmeqcpq22q8dpj043cg9vjdrl0")]
    [InlineData("00000000-0000-0000-0000-000000000001", "AAMk/synthetic+event==", 0, "ogjbsap72fj29iretvq7qq0nmbcm6s9rl9j5bh4ic1tmdc19e4f0")]
    [InlineData("00000000-0000-0000-0000-000000000001", "cf-marker", 0, "2bq7bh4aafg1n8esdl0liqlc8necr3b7oe1buoilseq40sfl54ag")]
    [InlineData("00000000-0000-0000-0000-000000000001", "synthetic-event-1", 2147483647, "aoedgg70umcoa8ebllcqm5vn5n8ut5hvf03ho372fss7ufk001qg")]
    [InlineData("00000000-0000-0000-0000-000000000001", "Contoso série 1", 0, "tnn7sspp2iuot8fn9pgsl2f3g6f5vuhqqk6pf5hfov34daqomhjg")]
    public void For_FixedInputs_GivesTheIdsOfEveryRelease(string flowId, string source, int generation, string expected)
    {
        // Act
        var id = MirrorEventId.For(Guid.Parse(flowId), source, generation);

        // Assert
        Assert.Equal(expected, id);
    }

    [Fact]
    public void For_ManyInputs_Gives52CharactersOfLowerCaseBase32Hex()
    {
        // Arrange
        var flowId = Guid.Parse("00000000-0000-0000-0000-000000000003");

        // Act
        var ids = Enumerable.Range(0, 500).Select(index => MirrorEventId.For(flowId, $"synthetic-event-{index}", index % 3)).ToList();

        // Assert
        Assert.All(ids, id =>
        {
            Assert.Equal(MirrorEventId.Length, id.Length);
            Assert.All(id, character => Assert.Contains(character, "0123456789abcdefghijklmnopqrstuv"));
            Assert.True(MirrorEventId.IsValidEventId(id));
        });
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void For_SameInputs_GivesTheSameId()
    {
        // Arrange
        var flowId = Guid.Parse("00000000-0000-0000-0000-000000000004");

        // Act
        var first = MirrorEventId.For(flowId, "synthetic-event-1", 3);
        var second = MirrorEventId.For(flowId, "synthetic-event-1", 3);

        // Assert
        Assert.Equal(first, second);
    }

    [Fact]
    public void For_NextGeneration_GivesAnotherId()
    {
        // Arrange
        var flowId = Guid.Parse("00000000-0000-0000-0000-000000000004");

        // Act
        var ids = Enumerable.Range(0, 5).Select(generation => MirrorEventId.For(flowId, "synthetic-event-1", generation));

        // Assert
        Assert.Equal(5, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData("synthetic\nevent", 0)]
    [InlineData("", 0)]
    [InlineData("synthetic-event-1", -1)]
    public void For_InputThatCouldCollide_IsRefused(string source, int generation)
    {
        // Act
        var refusal = Record.Exception(() => MirrorEventId.For(Guid.Parse("00000000-0000-0000-0000-000000000001"), source, generation));

        // Assert
        Assert.IsAssignableFrom<ArgumentException>(refusal);
    }

    [Theory]
    [InlineData("abcde", true)]
    [InlineData("0123456789abcdefghijklmnopqrstuv", true)]
    [InlineData("abcd", false)]
    [InlineData("abcdw", false)]
    [InlineData("ABCDE", false)]
    [InlineData("abc-de", false)]
    [InlineData(null, false)]
    public void IsValidEventId_Id_FollowsGooglesRule(string? id, bool valid)
    {
        // Act
        var isValid = MirrorEventId.IsValidEventId(id);

        // Assert
        Assert.Equal(valid, isValid);
    }

    [Fact]
    public void IsValidEventId_Length_IsAtMost1024()
    {
        // Act
        var longest = MirrorEventId.IsValidEventId(new string('a', 1024));
        var tooLong = MirrorEventId.IsValidEventId(new string('a', 1025));

        // Assert
        Assert.True(longest);
        Assert.False(tooLong);
    }
}

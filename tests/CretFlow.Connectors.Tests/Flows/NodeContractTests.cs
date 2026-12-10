using System.Reflection;
using System.Runtime.CompilerServices;
using CretFlow.Connectors.Flows;

namespace CretFlow.Connectors.Tests.Flows;

// The records the nodes exchange: what a producer must set, and that their content never reaches a log.
public sealed class NodeContractTests
{
    // S-023 sets the mark the title carries; S-044 stores it on the link (Link.Mark) for the count of unanswered
    // invitations, which the response state alone cannot give (an organizer's or an unrequested response has no mark).
    [Fact]
    public void MirrorEvent_Mark_IsRequiredAndOneOfTheFourMarks()
    {
        // Act
        var mark = typeof(MirrorEvent).GetProperty(nameof(MirrorEvent.Mark))!;

        // Assert
        Assert.Equal(typeof(MirrorMark), mark.PropertyType);
        Assert.NotNull(mark.GetCustomAttribute<RequiredMemberAttribute>());
        Assert.Equal(["None", "Unanswered", "Tentative", "Declined"], Enum.GetNames<MirrorMark>());
    }

    [Fact]
    public void MirrorEvent_ToString_NamesTheTypeOnly()
    {
        // Arrange
        var mirror = new MirrorEvent
        {
            Title = "[?] Contoso review",
            Start = MirrorTime.At(new DateTime(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc)),
            End = MirrorTime.At(new DateTime(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc)),
            Transparency = Transparency.Opaque,
            Visibility = Visibility.Default,
            Location = "Fabrikam office",
            Description = "Agenda for Alex Example",
            Reminders = ReminderMode.None,
            RecordedTitle = "[?] Contoso review",
            RecordedLocation = "Fabrikam office",
            ResponseState = ResponseStatus.NotResponded,
            Mark = MirrorMark.Unanswered,
            ContentHash = "synthetic-hash-1",
        };

        // Act
        var text = mirror.ToString();

        // Assert
        Assert.Equal(nameof(MirrorEvent), text);
        Assert.Equal(MirrorMark.Unanswered, mirror.Mark);
    }
}

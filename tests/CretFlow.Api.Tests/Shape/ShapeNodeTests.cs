using System.Text.Json;
using CretFlow.Api.Flows;
using CretFlow.Api.Flows.Shape;
using CretFlow.Connectors.Flows;
using Microsoft.Extensions.DependencyInjection;
using static CretFlow.Api.Tests.Shape.ShapeFixtures;

namespace CretFlow.Api.Tests.Shape;

// The node as the executor finds it, its purity and what it never shows of an appointment.
public sealed class ShapeNodeTests
{
    [Fact]
    public void Catalogue_CalendarShape_IsAProcessorNode()
    {
        // Arrange
        var services = new ServiceCollection().AddFlows().BuildServiceProvider();
        using var scope = services.CreateScope();

        // Act
        var node = scope.ServiceProvider.GetRequiredService<NodeTypeCatalogue>().Find(CalendarShapeNodeType.TypeKey);

        // Assert
        Assert.IsType<IProcessorNode>(node, exactMatch: false);
    }

    [Fact]
    public void Shape_SameEventAndSettingsTwice_GivesEqualResults()
    {
        // Act
        var first = Mirror(Invitation(), ShapeSettings(CalendarShapeSettings.Full));
        var second = Mirror(Invitation(), ShapeSettings(CalendarShapeSettings.Full));

        // Assert
        Assert.Equal(first, second);
    }

    [Fact]
    public void Shape_RemovalOrUnreadableItem_IsRefusedNamingOnlyTheItemsType()
    {
        // Arrange
        var node = new CalendarShapeNodeType();
        var settings = node.DefaultSettings;

        // Act
        var removal = Assert.Throws<ArgumentException>(() => node.Shape(new SourceRemoval(SourceKey), settings));
        var unreadable = Assert.Throws<ArgumentException>(() => node.Shape(new SourceUnreadable(SourceKey, "unavailable"), settings));

        // Assert
        Assert.DoesNotContain(SourceKey, removal.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(SourceUnreadable), unreadable.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ShapeResults_ToString_ShowNothingOfTheAppointment()
    {
        // Act
        var texts = new[]
        {
            Mirror(Invitation(), ShapeSettings(CalendarShapeSettings.Full)).ToString(),
            ShapeOf(Meeting() with { ResponseStatus = ResponseStatus.Declined }).ToString(),
        };

        // Assert
        Assert.All(texts, text => Assert.DoesNotContain("Contoso", text, StringComparison.Ordinal));
    }

    // Text from the source can hold anything; the mirror's single-line fields get none of the line breaks or control
    // characters, and no field keeps half of a surrogate pair.
    [Fact]
    public void Shape_TextsWithLineBreaksControlCharactersAndLoneSurrogates_GivesSingleLineTitleAndWellFormedTexts()
    {
        // Arrange
        var source = Invitation() with
        {
            Subject = "Contoso\r\nreview\u0007now  \ud83d\ude00 e\u0301 \ud800",
            LocationDisplayName = "Fabrikam\noffice\udc00",
            OrganizerName = "Robin\u0000Sample",
            Body = new EventBody("Agenda\u0001\r\nnext\u2029line \udbff", BodyContentType.Text),
        };

        // Act
        var mirror = Mirror(source, ShapeSettings(CalendarShapeSettings.Full));

        // Assert
        Assert.Equal("[?] Contoso review now  \ud83d\ude00 e\u0301 \ufffd", mirror.Title);
        Assert.Equal("Fabrikam office\ufffd", mirror.Location);
        Assert.Contains("Organizer: Robin Sample\n", mirror.Description, StringComparison.Ordinal);
        Assert.EndsWith("\n\nAgenda\nnext\nline \ufffd", mirror.Description, StringComparison.Ordinal);
        foreach (var text in Texts(mirror))
        {
            Assert.DoesNotContain(text, c => char.IsControl(c) && c != '\n');
            Assert.True(IsWellFormed(text));
        }
    }

    [Fact]
    public void Shape_SettingsNotAnObject_IsRefusedWithoutContent()
    {
        // Arrange
        var settings = JsonSerializer.SerializeToElement("not settings");

        // Act
        var exception = Record.Exception(() => ShapeOf(Invitation(), settings));

        // Assert
        Assert.NotNull(exception);
        Assert.DoesNotContain("Contoso", exception.Message, StringComparison.Ordinal);
    }

    private static bool IsWellFormed(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(text[i]))
            {
                return false;
            }
        }

        return true;
    }
}

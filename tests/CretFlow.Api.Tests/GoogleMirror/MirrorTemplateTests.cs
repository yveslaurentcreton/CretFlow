using System.Net;
using CretFlow.Api.Connections;
using CretFlow.Api.Tests.Flows;
using CretFlow.Connectors.Google.Events;

namespace CretFlow.Api.Tests.GoogleMirror;

// The first mirror as the owner makes it: a flow created through the API from the calendar mirror template, enabled
// through the API, and run by the executor against both fakes.
public sealed class MirrorTemplateTests
{
    [Fact]
    public async Task Run_FlowCreatedFromTheTemplateThroughTheApi_MirrorsANewInvitationToTheTargetCalendar()
    {
        // Arrange
        using var world = await MirrorWorld.ConnectedAsync();
        await FlowManagementSeed.ChangeConnectionAsync(world.World.Application, world.TargetId, connection =>
            Assert.IsType<ConnectionChange.Applied>(connection.ChooseTargetCalendar(MirrorWorld.CalendarId, MirrorWorld.CalendarName)));
        using var browser = await Browser.WithOwnerAsync(world.World.Application);
        var flowId = await FlowManagementSeed.CreatedAsync(browser, "Contoso mirror", world.SourceId, world.TargetId);
        Assert.Equal(HttpStatusCode.NoContent, await browser.StatusAsync(HttpMethod.Post, $"/api/flows/{flowId}/enable"));
        world.UseFlow(flowId);
        var id = world.Graph.Add("Contoso review", MirrorWorld.NextWeek, TimeSpan.FromHours(1), new FakeEventDetails { Response = "notResponded" });

        // Act
        await world.RunExpectingAsync();

        // Assert
        var mirror = Assert.Single(world.Visible);
        Assert.Equal(MirrorEventId.For(flowId, id, 0), mirror.Id);
        Assert.Equal("[?] Contoso review", mirror.Title);
        Assert.Equal("Contoso office", mirror.Location);
        Assert.Equal((false, 0), (mirror.RemindersUseDefault, mirror.ReminderOverrides));
        Assert.Equal(mirror.Id, (await world.LinkAsync(id)).TargetId);
    }
}

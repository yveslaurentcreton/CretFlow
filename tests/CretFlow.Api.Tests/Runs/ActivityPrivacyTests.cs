using System.Text.Json;
using CretFlow.Api.Flows.Shape;
using CretFlow.Connectors.Flows;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;

namespace CretFlow.Api.Tests.Runs;

// What a mirror flow stores and logs of calendar content (REQ-058, REQ-060), over the real shape processor: subjects,
// and locations that changed, only in run items; nothing with titles off or at busy only; and nothing in logs or
// exported spans.
public sealed class ActivityPrivacyTests
{
    private const string Subject = "Contoso quarterly budget review";
    private const string MovedSubject = "Contoso quarterly budget review, moved";
    private const string Location = "Fabrikam meeting room Aurora";
    private const string MovedLocation = "Northwind Traders hall Borealis";
    private const string Body = "Agenda for the synthetic budget review: forecast and staffing.";
    private const string Attendee = "alex@example.com";
    private const string OtherAttendee = "robin@example.org";
    private const string Organizer = "Robin Sample";
    private const string JoinUrl = "https://meet.contoso.example/join/synthetic-meeting-1";
    private const int FlushTimeoutMilliseconds = 1000;

    private static readonly string[] NeverStored = [Body, Attendee, OtherAttendee, Organizer, JoinUrl];

    private static readonly string[] Content = [Subject, MovedSubject, Location, MovedLocation, Body, Attendee, OtherAttendee, Organizer, JoinUrl];

    // REQ-058, first scenario.
    [Fact]
    public async Task Run_FixtureEvents_StoresSubjectsAndChangedLocationsOnlyInRunItemsAndNothingElse()
    {
        // Arrange
        using var world = new RunWorld();
        var flowId = await ShapedFlow.ActiveAsync(world);

        // Act
        await RunFixtureAsync(world, flowId);

        // Assert
        AssertNotStored(world, NeverStored);
        Assert.Equal(["RunItemFields.After", "RunItemFields.Before", "RunItems.Title"], StoredContent.ColumnsHolding(world.Directory, Subject));
        Assert.Equal(["RunItemFields.After", "RunItems.Title"], StoredContent.ColumnsHolding(world.Directory, MovedSubject));
        Assert.Equal(["RunItemFields.After", "RunItemFields.Before"], StoredContent.ColumnsHolding(world.Directory, Location));
        Assert.Equal(["RunItemFields.After"], StoredContent.ColumnsHolding(world.Directory, MovedLocation));
    }

    // REQ-058, second scenario.
    [Fact]
    public async Task Run_TitlesOff_StoresNoSubjectAndNoLocation()
    {
        // Arrange
        using var world = new RunWorld();
        await ShapedFlow.SetTitleRetentionAsync(world, 0);
        var flowId = await ShapedFlow.ActiveAsync(world);

        // Act
        await RunFixtureAsync(world, flowId);

        // Assert
        AssertNotStored(world, Content);
    }

    // REQ-058, third scenario.
    [Fact]
    public async Task Run_FlowAtBusyOnly_StoresNoSubjectAndNoLocation()
    {
        // Arrange
        using var world = new RunWorld();
        var flowId = await ShapedFlow.ActiveAsync(world, detailLevel: CalendarShapeSettings.BusyOnly);

        // Act
        await RunFixtureAsync(world, flowId);

        // Assert
        AssertNotStored(world, Content);
        Assert.NotEmpty(await world.LinksAsync(flowId));
    }

    // REQ-060, first scenario, extended to the mirror: the run, and the history read through the API.
    [Fact]
    public async Task Run_FixtureEventsWithTelemetryExported_LogsAndSpansHoldNoContent()
    {
        // Arrange
        await using var collector = await OtlpCollectorStub.StartAsync();
        using var world = new RunWorld(application => application
            .WithSetting("OTEL_EXPORTER_OTLP_ENDPOINT", collector.Endpoint)
            .WithSetting("OTEL_EXPORTER_OTLP_PROTOCOL", "http/protobuf"));
        var flowId = await ShapedFlow.ActiveAsync(world);
        using var browser = await Browser.WithOwnerAsync(world.Application);

        // Act
        var runs = await RunFixtureAsync(world, flowId);
        var linkId = (await world.LinksAsync(flowId))[0].Id;
        await HistoryApi.GetAsync(browser, "/api/runs");
        await HistoryApi.GetAsync(browser, $"/api/runs/{runs[^1]}");
        await HistoryApi.GetAsync(browser, $"/api/links/{linkId}/history");
        var found = await HistoryApi.GetAsync(browser, "/api/runs/search?q=" + Uri.EscapeDataString(Subject));
        await Eventually.WaitUntilAsync("the history requests' spans at the collector", () =>
        {
            world.Application.Services.GetRequiredService<TracerProvider>().ForceFlush(FlushTimeoutMilliseconds);
            world.Application.Services.GetRequiredService<LoggerProvider>().ForceFlush(FlushTimeoutMilliseconds);
            return collector.Bodies("/v1/traces").Any(body => body.Contains("/api/runs/search", StringComparison.Ordinal))
                && collector.ReceivedPaths.Contains("/v1/logs");
        });

        // Assert
        Assert.NotEmpty(found.GetProperty("items").EnumerateArray());
        Assert.Contains(world.Application.Logs.Entries, entry => entry.Message.Contains(runs[0].ToString(), StringComparison.Ordinal));
        var exported = collector.Bodies("/v1/traces").Concat(collector.Bodies("/v1/logs")).ToList();
        Assert.Contains(exported, body => body.Contains(runs[0].ToString(), StringComparison.Ordinal));
        foreach (var text in Content)
        {
            Assert.DoesNotContain(world.Application.Logs.Entries, entry => entry.Message.Contains(text, StringComparison.Ordinal) || entry.Exception?.ToString().Contains(text, StringComparison.Ordinal) == true);
            Assert.DoesNotContain(exported, body => body.Contains(text, StringComparison.Ordinal));
        }
    }

    // Two invitations with a subject, a location, a body, attendees, an organizer and a join link; then the first moves
    // and its subject and location change.
    private static async Task<List<Guid>> RunFixtureAsync(RunWorld world, Guid flowId)
    {
        var meeting = ShapedFlow.Invitation("event-1", Subject, RunWorld.At(14, 10)) with
        {
            LocationDisplayName = Location,
            Body = new EventBody($"{Body} Attendees: {Attendee}, {OtherAttendee}.", BodyContentType.Text),
            OrganizerName = Organizer,
            AttendeeCount = 2,
            JoinUrl = JoinUrl,
        };
        world.Source.Batch(null, "cursor-1", SyntheticSource.Upsert(meeting), SyntheticSource.Upsert(meeting with { SourceKey = "event-2", StartUtc = RunWorld.At(15, 10), EndUtc = RunWorld.At(15, 11) }));
        world.Source.Batch("cursor-1", "cursor-2", SyntheticSource.Upsert(meeting with { Subject = MovedSubject, LocationDisplayName = MovedLocation, StartUtc = RunWorld.At(14, 11), EndUtc = RunWorld.At(14, 12) }));
        List<Guid> runs = [(await world.RunAsync(flowId)).RunId(), (await world.RunAsync(flowId)).RunId()];
        Assert.Equal(3, world.Target.Writes);
        return runs;
    }

    private static void AssertNotStored(RunWorld world, IEnumerable<string> texts)
    {
        var files = StoredContent.Files(world.Directory);
        Assert.Contains(files, file => file.EndsWith("cretflow.db", StringComparison.Ordinal));
        foreach (var text in texts)
        {
            Assert.All(files, file => Assert.False(StoredContent.FileContains(file, text), $"{Path.GetFileName(file)} holds a fixture value it must not hold."));
        }
    }
}

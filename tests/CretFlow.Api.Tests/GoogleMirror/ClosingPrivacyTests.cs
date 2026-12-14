using CretFlow.Api.Attention;
using CretFlow.Api.Flows;
using CretFlow.Api.Runs;
using CretFlow.Api.Tests.Flows;
using CretFlow.Api.Tests.Runs;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;

namespace CretFlow.Api.Tests.GoogleMirror;

// The milestone's closing privacy check (S-039; REQ-058 and REQ-060, first scenarios) over the real chain: the
// Microsoft 365 trigger against the fake Graph, the shape, and the Google action against the fake Google calendar, with
// telemetry exported to the collector stub (the fakes answer in place of the network handler, so the client spans of
// the Calendar API's requests are GoogleSpanRedactionTests' part). Fixture events with subjects, locations, bodies, an organizer and attendees
// are mirrored, changed and removed; the flow then fails for over an hour, so that it is late, has its attention item
// and its stop marker; the activity retention runs and the application stops. Subjects and locations are only in run
// items (a created mirror's item records its location as the value after, an update's the values before and after);
// bodies, the organizer, attendees and tokens are nowhere, and neither is any of them anywhere else: not in the bytes of the data files, the logs, the exported spans and
// logs, the attention items or the marker.
public sealed class ClosingPrivacyTests
{
    private const int FlushTimeoutMilliseconds = 1000;

    private const string Subject = "Contoso closing check budget review";
    private const string ChangedSubject = "Contoso closing check budget review, second round";
    private const string OtherSubject = "Fabrikam closing check staffing call";
    private const string Location = "Fabrikam closing check room Aurora";
    private const string ChangedLocation = "Northwind Traders closing check hall Borealis";
    private const string OtherLocation = "Northwind Traders closing check lobby";
    private const string Body = "Closing check agenda: forecast, staffing and the synthetic budget";
    private const string OtherBody = "Closing check notes for the staffing call";
    private const string OrganizerName = "Robin Sample of the closing check";
    private const string OrganizerAddress = "closing.check.organizer@example.com";

    // The fake Graph's attendees of every event.
    private static readonly string[] Attendees = ["attendee01@example.com", "attendee02@example.com", "Attendee 01", "Attendee 02"];

    private static readonly string[] Subjects = [Subject, ChangedSubject, OtherSubject];

    private static readonly string[] Locations = [Location, ChangedLocation, OtherLocation];

    private static readonly string[] NeverStored = [Body, OtherBody, OrganizerName, OrganizerAddress, .. Attendees];

    // Where the activity history keeps titles and the changed fields' values; nowhere else may hold a subject or a
    // changed location.
    private static readonly string[] ActivityColumns = ["RunItemFields.After", "RunItemFields.Before", "RunItems.Title"];

    [Fact]
    public async Task RealChain_FixtureEventsMirroredChangedRemovedThenLate_ContentOnlyInRunItemsAndNowhereElse()
    {
        // Arrange
        await using var collector = await OtlpCollectorStub.StartAsync();
        // At "Full", so that the bodies go through the whole chain to Google, the one place they belong.
        using var world = await MirrorWorld.StartAsync(definition => FlowSeed.NodeSettings(definition, "shape")["detailLevel"] = "full", application => application
            .WithSetting("OTEL_EXPORTER_OTLP_ENDPOINT", collector.Endpoint)
            .WithSetting("OTEL_EXPORTER_OTLP_PROTOCOL", "http/protobuf")
            .WithServices(services =>
            {
                // The token endpoint's fake answers every other outbound client; the exporters reach the collector.
                foreach (var exporter in (string[])["OtlpTraceExporter", "OtlpLogExporter", "OtlpMetricExporter"])
                {
                    services.AddHttpClient(exporter).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler());
                }
            }));
        var meeting = world.Graph.Add(Subject, MirrorWorld.NextWeek, TimeSpan.FromHours(1), Details(Location, Body));
        var call = world.Graph.Add(OtherSubject, MirrorWorld.NextWeek.AddDays(1), TimeSpan.FromHours(1), Details(OtherLocation, OtherBody));

        // Act: mirrored, changed, removed.
        await world.RunExpectingAsync();
        world.Graph.Change(meeting, details => details with { Subject = ChangedSubject, Location = ChangedLocation });
        await world.RunExpectingAsync();
        world.Graph.Cancel(call);
        await world.RunExpectingAsync();
        var mirrored = Assert.Single(world.Visible);
        Assert.Equal("[?] " + ChangedSubject, mirrored.Title);
        Assert.Contains(Body, mirrored.Description, StringComparison.Ordinal);

        // Act: an hour and more of failing runs, with the minute's checks.
        for (var minutes = 0; minutes < 70; minutes += 10)
        {
            world.World.Clock.Advance(TimeSpan.FromMinutes(10));
            world.Graph.FailNext(GraphFault.Unreadable, GraphCall.Delta);
            await world.RunExpectingAsync(RunOutcome.Failed);
            await world.CheckAsync();
        }

        var marker = Assert.Single(world.VisibleMarkers());
        Assert.True(Assert.Single(await world.AttentionAsync(AttentionKinds.FlowLate)).IsOpen);

        // Act: the retention, the history read through the API, and the spans and logs exported.
        await using (var scope = world.World.Application.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ApplyActivityRetention>().ExecuteAsync(TestContext.Current.CancellationToken);
        }

        using (var browser = await Browser.WithOwnerAsync(world.World.Application))
        {
            await FlowManagementSeed.GetAsync(browser, "/api/flows");
            await FlowManagementSeed.GetAsync(browser, "/api/attention?state=open");
            await FlowManagementSeed.GetAsync(browser, "/api/runs");
        }

        await Eventually.WaitUntilAsync("the run's spans and logs at the collector", () =>
        {
            world.World.Application.Services.GetRequiredService<TracerProvider>().ForceFlush(FlushTimeoutMilliseconds);
            world.World.Application.Services.GetRequiredService<LoggerProvider>().ForceFlush(FlushTimeoutMilliseconds);
            return collector.Bodies("/v1/traces").Any(body => body.Contains("/api/attention", StringComparison.Ordinal))
                && collector.ReceivedPaths.Contains("/v1/logs");
        });
        var whileRunning = DataFiles.Read(world.World.Directory);
        var logs = world.World.Application.Logs.Entries;
        var exported = collector.Bodies("/v1/traces").Concat(collector.Bodies("/v1/logs")).ToList();
        world.World.Application.Dispose();
        var stopped = DataFiles.Read(world.World.Directory);

        // Assert: the database's columns.
        foreach (var text in Subjects.Concat(Locations))
        {
            Assert.Subset(ActivityColumns.ToHashSet(), StoredContent.ColumnsHolding(world.World.Directory, text).ToHashSet());
        }

        Assert.NotEmpty(StoredContent.ColumnsHolding(world.World.Directory, ChangedSubject));
        Assert.Contains("RunItemFields.After", StoredContent.ColumnsHolding(world.World.Directory, ChangedLocation));

        // Assert: the bytes of every data file, while running and after the stop.
        var tokens = world.Tokens.IssuedAndReceivedValues;
        Assert.NotEmpty(tokens);
        foreach (var file in whileRunning.Concat(stopped))
        {
            foreach (var text in NeverStored.Concat(tokens))
            {
                Assert.False(StoredContent.Contains(file, text), $"{file.Name} holds {text}, a fixture value or a token it must not hold.");
            }
        }

        // Assert: the logs, the exported spans and logs, and the marker.
        var everything = Subjects.Concat(Locations).Concat(NeverStored).Concat(tokens).ToList();
        Assert.Contains(logs, entry => entry.Message.Contains(world.FlowId.ToString(), StringComparison.Ordinal));
        foreach (var text in everything)
        {
            Assert.DoesNotContain(logs, entry => entry.Message.Contains(text, StringComparison.Ordinal) || entry.Exception?.ToString().Contains(text, StringComparison.Ordinal) == true);
            Assert.DoesNotContain(exported, body => body.Contains(text, StringComparison.Ordinal));
            Assert.DoesNotContain(text, marker.Title!, StringComparison.Ordinal);
            Assert.DoesNotContain(text, marker.Description!, StringComparison.Ordinal);
            Assert.DoesNotContain(text, marker.Json, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(exported, body => body.Contains(MirrorWorld.CalendarId, StringComparison.Ordinal));
    }

    private static FakeEventDetails Details(string location, string body) => new()
    {
        Location = location,
        BodyContent = $"<p>{body}</p>",
        OrganizerName = OrganizerName,
        OrganizerAddress = OrganizerAddress,
        AttendeeCount = 2,
        Response = "notResponded",
    };
}

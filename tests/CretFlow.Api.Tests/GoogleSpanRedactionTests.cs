using System.Net;
using System.Net.Sockets;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Google;
using CretFlow.Connectors.Google.Events;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;

namespace CretFlow.Api.Tests;

// The Google calendar id in exported spans (REQ-060, decided in S-039): a primary calendar's id is the owner's address,
// and the Calendar API has it in the path, which url.full keeps. With an OTLP endpoint set, the Calendar API's requests
// go through the real HTTP handler, whose runtime instrumentation makes the spans, to a local stand-in for Google; the
// collector stub then receives spans that name the operation but neither the calendar id nor an event id.
public sealed class GoogleSpanRedactionTests : IDisposable
{
    private const string AccessToken = "synthetic-access-token-1";
    private const string CalendarId = "alex@example.com";
    private const int FlushTimeoutMilliseconds = 1000;

    private static readonly Guid FlowId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    private readonly TestDirectory _directory = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task CalendarApiRequests_PrimaryCalendarWithOtlpEndpoint_ExportedSpansHoldNeitherTheCalendarIdNorAnEventId()
    {
        // Arrange
        await using var collector = await OtlpCollectorStub.StartAsync();
        await using var google = await GoogleStandIn.StartAsync();
        using var application = new CretFlowApplication(_directory)
            .WithSetting("OTEL_EXPORTER_OTLP_ENDPOINT", collector.Endpoint)
            .WithSetting("OTEL_EXPORTER_OTLP_PROTOCOL", "http/protobuf")
            .WithServices(services => services.AddHttpClient(GoogleCalendarApi.HttpClientName)
                .ConfigureHttpClient(client => client.BaseAddress = new Uri($"http://{GoogleCalendarApi.Host}/"))
                .ConfigurePrimaryHttpMessageHandler(google.CreateHandler));
        var eventId = MirrorEventId.For(FlowId, "synthetic-source-1", 0);

        // Act
        var calendars = application.Services.GetRequiredService<IGoogleCalendarListClient>();
        var events = application.Services.GetRequiredService<IGoogleCalendarEventsClient>();
        await calendars.GetCalendarAsync(AccessToken, CalendarId, CalendarAccess.Owned, Token);
        await calendars.GetCalendarAsync(AccessToken, CalendarId, CalendarAccess.Created, Token);
        await events.GetAsync(AccessToken, CalendarId, eventId, Token);
        await events.DeleteAsync(AccessToken, CalendarId, eventId, Token);
        await events.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(FlowId), new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc), null, Token);
        await Eventually.WaitUntilAsync("the Calendar API's spans at the collector", () =>
        {
            application.Services.GetRequiredService<TracerProvider>().ForceFlush(FlushTimeoutMilliseconds);
            return collector.Bodies("/v1/traces").Sum(body => Occurrences(body, GoogleCalendarApi.Host + "/calendar/v3/")) >= 5;
        });

        // Assert
        Assert.Equal(5, google.Paths.Count);
        Assert.All(google.Paths, path => Assert.Contains(CalendarId, path, StringComparison.Ordinal));
        var exported = string.Concat(collector.Bodies("/v1/traces"));
        Assert.Contains($"http://{GoogleCalendarApi.Host}/calendar/v3/users/me/calendarList/-", exported, StringComparison.Ordinal);
        Assert.Contains($"http://{GoogleCalendarApi.Host}/calendar/v3/calendars/-/events/-", exported, StringComparison.Ordinal);
        Assert.Contains($"http://{GoogleCalendarApi.Host}/calendar/v3/calendars/-/events?*", exported, StringComparison.Ordinal);
        Assert.DoesNotContain("alex", exported, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("example.com", exported, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(eventId, exported, StringComparison.Ordinal);
        Assert.DoesNotContain(FlowId.ToString(), exported, StringComparison.Ordinal);
        Assert.DoesNotContain(AccessToken, exported, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://www.googleapis.com/calendar/v3/calendars/alex%40example.com/events/abc123?sendUpdates=none", "https://www.googleapis.com/calendar/v3/calendars/-/events/-?*")]
    [InlineData("https://www.googleapis.com/calendar/v3/users/me/calendarList?minAccessRole=owner", "https://www.googleapis.com/calendar/v3/users/me/calendarList?*")]
    [InlineData("https://www.googleapis.com/calendar/v3/calendars", "https://www.googleapis.com/calendar/v3/calendars")]
    public void Of_CalendarApiAddress_ReplacesEveryIdAndTheQuery(string address, string expected) =>
        Assert.Equal(expected, GoogleSpanRedaction.Of(new Uri(address)));

    private static int Occurrences(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    // Answers every request on a local port as Google would answer a calendar, an event and a list, and records the
    // request lines; the handler it gives connects every request there, whatever its host. Plain sockets rather than
    // ASP.NET Core, whose server spans the application's tracer would record beside the client spans in this process.
    private sealed class GoogleStandIn : IAsyncDisposable
    {
        private const string Body = """{"id":"synthetic-id","summary":"Contoso","etag":"\"1\"","status":"confirmed","items":[]}""";

        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<string> _paths = [];
        private readonly CancellationTokenSource _stop = new();
        private Task? _serving;

        public IReadOnlyList<string> Paths
        {
            get
            {
                lock (_paths)
                {
                    return [.. _paths];
                }
            }
        }

        public static Task<GoogleStandIn> StartAsync()
        {
            var standIn = new GoogleStandIn();
            standIn._listener.Start();
            standIn._serving = standIn.ServeAsync();
            return Task.FromResult(standIn);
        }

        public SocketsHttpHandler CreateHandler()
        {
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            return new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                ConnectCallback = async (_, cancellationToken) =>
                {
                    var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), cancellationToken);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                },
            };
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            try
            {
                await _serving!;
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
            }

            _stop.Dispose();
        }

        private async Task ServeAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);
                var requestLine = await reader.ReadLineAsync(_stop.Token) ?? "";
                var length = 0;
                for (var header = await reader.ReadLineAsync(_stop.Token); !string.IsNullOrEmpty(header); header = await reader.ReadLineAsync(_stop.Token))
                {
                    if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    {
                        length = int.Parse(header["Content-Length:".Length..].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                    }
                }

                if (length > 0)
                {
                    await reader.ReadAsync(new char[length], _stop.Token);
                }

                var parts = requestLine.Split(' ');
                lock (_paths)
                {
                    _paths.Add(Uri.UnescapeDataString(parts.Length > 1 ? parts[1] : ""));
                }

                var response = parts[0] == "DELETE"
                    ? "HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"
                    : $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {System.Text.Encoding.UTF8.GetByteCount(Body)}\r\nConnection: close\r\n\r\n{Body}";
                await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(response), _stop.Token);
            }
        }
    }
}

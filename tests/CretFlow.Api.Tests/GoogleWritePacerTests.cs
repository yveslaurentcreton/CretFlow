using CretFlow.Connectors.Google;
using CretFlow.Connectors.Google.Events;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// REQ-046: at most 5 writes in any second to one calendar of one connection, on the application's clock.
public sealed class GoogleWritePacerTests : IDisposable
{
    private const string AccessToken = "synthetic-access-token-1";
    private const string CalendarId = "clients@group.calendar.example";

    private static readonly Guid ConnectionId = Guid.Parse("00000000-0000-0000-0000-000000000011");
    private static readonly Guid FlowId = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly DateTime Monday = new(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 10, 8, 0, 0, TimeSpan.Zero));
    private readonly FakeGoogleCalendar _google = new();
    private readonly HttpClient _http;
    private readonly GoogleCalendarEventsClient _client;
    private readonly GoogleWritePacer _pacer;

    public GoogleWritePacerTests()
    {
        _google.Clock = _clock;
        _google.Add(CalendarId, "Clients", "owner");
        _http = new HttpClient(_google.CreateHandler()) { BaseAddress = GoogleCalendarApi.BaseAddress };
        _client = new GoogleCalendarEventsClient(_http, _clock, NullLogger<GoogleCalendarEventsClient>.Instance);
        _pacer = new GoogleWritePacer(_clock);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _http.Dispose();

    // REQ-046, first scenario, the client half: a first sync of 400 events.
    [Fact]
    public async Task Writes_400ToOneCalendar_NoSecondOfTheClockHoldsMoreThan5()
    {
        // Arrange
        var start = _clock.GetUtcNow();
        var writer = Task.Run(async () =>
        {
            for (var index = 0; index < 400; index++)
            {
                await _pacer.WaitForWriteAsync(ConnectionId, CalendarId, Token);
                var answer = await _client.InsertAsync(AccessToken, CalendarId, Body(index), Token);
                Assert.IsType<GoogleEventAnswer.Written>(answer);
            }
        }, Token);

        // Act
        for (var second = 1; ; second++)
        {
            var expected = Math.Min(5 * second, 400);
            await Eventually.WaitUntilAsync($"{expected} writes", () => _google.WriteTimes(CalendarId).Count >= expected || writer.IsFaulted);
            if (expected == 400 || writer.IsFaulted)
            {
                break;
            }

            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        await writer;

        // Assert
        var times = _google.WriteTimes(CalendarId);
        Assert.Equal(400, times.Count);
        Assert.Equal(400, _google.VisibleEvents(CalendarId).Count);
        Assert.All(times.GroupBy(time => (long)(time - start).TotalSeconds), second => Assert.True(second.Count() <= 5, $"Second {second.Key} holds {second.Count()} writes."));
        Assert.All(times, (time, index) => Assert.True(times.Count(other => other >= time && other < time.AddSeconds(1)) <= 5, $"The second from write {index} on holds more than 5 writes."));
        Assert.Equal(TimeSpan.FromSeconds(79), times[^1] - start);
    }

    [Fact]
    public async Task WaitForWrite_SixthInOneSecond_WaitsUntilTheFirstIsASecondOld()
    {
        // Arrange
        for (var index = 0; index < 5; index++)
        {
            await _pacer.WaitForWriteAsync(ConnectionId, CalendarId, Token);
        }

        _clock.Advance(TimeSpan.FromMilliseconds(400));

        // Act
        var sixth = _pacer.WaitForWriteAsync(ConnectionId, CalendarId, Token);
        var completedEarly = sixth.IsCompleted;
        _clock.Advance(TimeSpan.FromMilliseconds(599));
        var completedJustBefore = sixth.IsCompleted;
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        await sixth.WaitAsync(Eventually.Timeout, Token);

        // Assert
        Assert.False(completedEarly);
        Assert.False(completedJustBefore);
    }

    [Fact]
    public async Task WaitForWrite_OtherCalendarOrConnection_IsPacedApart()
    {
        // Arrange
        var otherConnection = Guid.Parse("00000000-0000-0000-0000-000000000012");
        for (var index = 0; index < 5; index++)
        {
            await _pacer.WaitForWriteAsync(ConnectionId, CalendarId, Token);
        }

        // Act
        var waits = new List<Task>();
        for (var index = 0; index < 5; index++)
        {
            waits.Add(_pacer.WaitForWriteAsync(ConnectionId, "other@group.calendar.example", Token));
            waits.Add(_pacer.WaitForWriteAsync(otherConnection, CalendarId, Token));
        }

        var sixth = _pacer.WaitForWriteAsync(ConnectionId, CalendarId, Token);

        // Assert
        Assert.All(waits, wait => Assert.True(wait.IsCompletedSuccessfully));
        Assert.False(sixth.IsCompleted);
    }

    [Fact]
    public async Task WaitForWrite_ManyWritersAtOnce_GoFiveASecondInTheOrderTheyCame()
    {
        // Arrange
        var released = new List<int>();
        var waits = Enumerable.Range(0, 12).Select(async index =>
        {
            await _pacer.WaitForWriteAsync(ConnectionId, CalendarId, Token);
            lock (released)
            {
                released.Add(index);
            }
        }).ToList();

        // Act
        var first = Released(released);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await Eventually.WaitUntilAsync("10 writers released", () => Released(released).Count == 10);
        var second = Released(released);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await Task.WhenAll(waits).WaitAsync(Eventually.Timeout, Token);

        // Assert
        Assert.Equal(Enumerable.Range(0, 5), first.Order());
        Assert.Equal(Enumerable.Range(0, 10), second.Order());
        Assert.Equal(12, Released(released).Count);
    }

    [Fact]
    public async Task WaitForWrite_Cancelled_IsCancelled()
    {
        // Arrange
        for (var index = 0; index < 5; index++)
        {
            await _pacer.WaitForWriteAsync(ConnectionId, CalendarId, Token);
        }

        using var cancellation = new CancellationTokenSource();

        // Act
        var sixth = _pacer.WaitForWriteAsync(ConnectionId, CalendarId, cancellation.Token);
        await cancellation.CancelAsync();
        var cancelled = await Record.ExceptionAsync(() => sixth);

        // Assert
        Assert.IsAssignableFrom<OperationCanceledException>(cancelled);
    }

    // The wall clock can be set back (a time synchronization, a host without a battery-backed clock); the writes keep
    // their pace and are not held for the time it went back.
    [Fact]
    public async Task WaitForWrite_WallClockSetBack_KeepsThePace()
    {
        // Arrange
        var clock = new WallClockSetBack(_clock);
        var pacer = new GoogleWritePacer(clock);
        for (var index = 0; index < 5; index++)
        {
            await pacer.WaitForWriteAsync(ConnectionId, CalendarId, Token);
        }

        clock.SetBack = TimeSpan.FromHours(1);

        // Act
        var sixth = pacer.WaitForWriteAsync(ConnectionId, CalendarId, Token);
        var completedEarly = sixth.IsCompleted;
        _clock.Advance(TimeSpan.FromSeconds(1));
        await sixth.WaitAsync(Eventually.Timeout, Token);

        // Assert
        Assert.False(completedEarly);
    }

    [Fact]
    public async Task Reads_ManyInOneSecond_AreNotPaced()
    {
        // Arrange
        var body = Body(0);
        await _client.InsertAsync(AccessToken, CalendarId, body, Token);

        // Act
        var reads = new List<GoogleEventAnswer>();
        for (var index = 0; index < 20; index++)
        {
            reads.Add(await _client.GetAsync(AccessToken, CalendarId, body.Id, Token));
            reads.Add(await _client.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(FlowId), Monday, Monday.AddDays(1), null, Token));
        }

        // Assert
        Assert.All(reads, read => Assert.True(read is GoogleEventAnswer.Found or GoogleEventPage));
        Assert.Single(_google.WriteTimes(CalendarId));
    }

    private static List<int> Released(List<int> released)
    {
        lock (released)
        {
            return [.. released];
        }
    }

    private static GoogleEventBody Body(int index) => new()
    {
        Id = MirrorEventId.For(FlowId, $"synthetic-event-{index}", 0),
        Title = "Contoso review",
        Start = GoogleEventTime.At(Monday.AddMinutes(index * 15)),
        End = GoogleEventTime.At(Monday.AddMinutes((index * 15) + 15)),
        Tags = MirrorTags.ForMirror(FlowId, $"synthetic-event-{index}"),
    };

    // The fake clock, with a wall clock that a test can set back; the timestamp and the timers run on as before.
    private sealed class WallClockSetBack(FakeTimeProvider clock) : TimeProvider
    {
        private readonly FakeTimeProvider _clock = clock;

        public TimeSpan SetBack { get; set; }

        public override long TimestampFrequency => _clock.TimestampFrequency;

        public override DateTimeOffset GetUtcNow() => _clock.GetUtcNow() - SetBack;

        public override long GetTimestamp() => _clock.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            _clock.CreateTimer(callback, state, dueTime, period);
    }
}

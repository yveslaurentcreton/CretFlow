using System.Net;
using CretFlow.Connectors.Google;
using CretFlow.Connectors.Google.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;

namespace CretFlow.Api.Tests;

// The events client as the application registers it, on the Calendar API's named client and its resilience handler:
// a 5xx or a timeout is retried for every method, since every write is idempotent by design, while throttling and every
// other 4xx reach the caller as an answer after one request (REQ-045).
public sealed class GoogleEventsResilienceTests : IDisposable
{
    private const string AccessToken = "synthetic-access-token-1";
    private const string CalendarId = "clients@group.calendar.example";

    private static readonly Guid FlowId = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly DateTime Monday = new(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);

    private readonly TestDirectory _directory = new();
    private readonly FakeGoogleCalendar _google = new();

    public GoogleEventsResilienceTests() => _google.Add(CalendarId, "Clients", "owner");

    public enum EventsCall
    {
        Insert,
        Get,
        Update,
        Delete,
        List,
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void Registration_EventsClientAndPacer_AreServedByTheApplication()
    {
        // Arrange
        using var application = Application();

        // Act
        var client = application.Services.GetRequiredService<IGoogleCalendarEventsClient>();
        var pacer = application.Services.GetRequiredService<GoogleWritePacer>();

        // Assert
        Assert.IsType<GoogleCalendarEventsClient>(client);
        Assert.Same(pacer, application.Services.GetRequiredService<GoogleWritePacer>());
    }

    [Theory]
    [InlineData(GoogleFault.Unavailable)]
    [InlineData(GoogleFault.Timeout)]
    public async Task EveryMethod_ServerFailureOrTimeout_IsRetriedAndThenAnswers(GoogleFault fault)
    {
        // Arrange
        using var application = Application();
        var client = application.Services.GetRequiredService<IGoogleCalendarEventsClient>();

        foreach (var call in Enum.GetValues<EventsCall>())
        {
            var body = await ExistingAsync(client, call);
            _google.FailNext(fault);
            var before = _google.Requests.Count;

            // Act
            var answer = await SendAsync(client, call, body);

            // Assert
            Assert.True(answer is GoogleEventAnswer.Written or GoogleEventAnswer.Found or GoogleEventAnswer.Deleted or GoogleEventPage, $"{call} answered {answer}.");
            Assert.Equal(2, _google.Requests.Count - before);
        }

        Assert.Empty(_google.Violations);
    }

    [Theory]
    [InlineData(GoogleFault.RateLimited, typeof(GoogleEventAnswer.RateLimited))]
    [InlineData(GoogleFault.RateLimitExceeded, typeof(GoogleEventAnswer.RateLimited))]
    [InlineData(GoogleFault.UserRateLimitExceeded, typeof(GoogleEventAnswer.RateLimited))]
    [InlineData(GoogleFault.QuotaExceeded, typeof(GoogleEventAnswer.QuotaExceeded))]
    [InlineData(GoogleFault.Unauthorized, typeof(GoogleEventAnswer.Unauthorized))]
    public async Task EveryMethod_ThrottlingQuotaOrUnauthorized_IsNotRetried(GoogleFault fault, Type expected)
    {
        // Arrange
        using var application = Application();
        var client = application.Services.GetRequiredService<IGoogleCalendarEventsClient>();

        foreach (var call in Enum.GetValues<EventsCall>())
        {
            var body = await ExistingAsync(client, call);
            _google.FailNext(fault, retryAfter: TimeSpan.FromSeconds(1));
            var before = _google.Requests.Count;

            // Act
            var answer = await SendAsync(client, call, body);

            // Assert
            Assert.IsType(expected, answer);
            Assert.Equal(1, _google.Requests.Count - before);
        }
    }

    [Fact]
    public async Task EveryMethod_GooglesOwnRefusals_AreNotRetried()
    {
        // Arrange
        using var application = Application();
        var client = application.Services.GetRequiredService<IGoogleCalendarEventsClient>();
        var body = Body("synthetic-event-1");
        var inserted = Assert.IsType<GoogleEventAnswer.Written>(await client.InsertAsync(AccessToken, CalendarId, body, Token)).Event;
        var unknown = MirrorEventId.For(FlowId, "synthetic-event-2", 0);
        var before = _google.Requests.Count;

        // Act
        GoogleEventAnswer[] answers =
        [
            await client.InsertAsync(AccessToken, CalendarId, body, Token),
            await client.UpdateAsync(AccessToken, CalendarId, body.Id, body, "\"0000000000000000\"", Token),
            await client.GetAsync(AccessToken, CalendarId, unknown, Token),
            await client.DeleteAsync(AccessToken, CalendarId, body.Id, Token),
            await client.DeleteAsync(AccessToken, CalendarId, body.Id, Token),
            await client.UpdateAsync(AccessToken, CalendarId, unknown, body, inserted.ETag!, Token),
        ];

        // Assert
        Assert.Equal(
            [typeof(GoogleEventAnswer.AlreadyExists), typeof(GoogleEventAnswer.PreconditionFailed), typeof(GoogleEventAnswer.NotFound), typeof(GoogleEventAnswer.Deleted), typeof(GoogleEventAnswer.Gone), typeof(GoogleEventAnswer.NotFound)],
            answers.Select(answer => answer.GetType()));
        Assert.Equal(answers.Length, _google.Requests.Count - before);
    }

    [Fact]
    public async Task ResilienceOptions_EventsAndCalendarRequests_AreRetriedAndCountedAsEachMustBe()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        var resilience = application.Services.GetRequiredService<IOptionsMonitor<HttpStandardResilienceOptions>>().Get($"{GoogleCalendarApi.HttpClientName}-standard");

        // Act
        var eventsWriteAfter503 = await resilience.Retry.ShouldHandle(RetryArguments(HttpMethod.Put, HttpStatusCode.ServiceUnavailable, events: true));
        var eventsReadAfter429 = await resilience.Retry.ShouldHandle(RetryArguments(HttpMethod.Get, HttpStatusCode.TooManyRequests, events: true));
        var eventsWriteAfter403 = await resilience.Retry.ShouldHandle(RetryArguments(HttpMethod.Post, HttpStatusCode.Forbidden, events: true));
        var eventsReadAfter408 = await resilience.Retry.ShouldHandle(RetryArguments(HttpMethod.Get, HttpStatusCode.RequestTimeout, events: true));
        var calendarInsertAfter503 = await resilience.Retry.ShouldHandle(RetryArguments(HttpMethod.Post, HttpStatusCode.ServiceUnavailable, events: false));
        var calendarReadAfter503 = await resilience.Retry.ShouldHandle(RetryArguments(HttpMethod.Get, HttpStatusCode.ServiceUnavailable, events: false));
        var breakerCounts429 = await resilience.CircuitBreaker.ShouldHandle(BreakerArguments(HttpStatusCode.TooManyRequests));
        var breakerCounts503 = await resilience.CircuitBreaker.ShouldHandle(BreakerArguments(HttpStatusCode.ServiceUnavailable));

        // Assert
        Assert.True(eventsWriteAfter503);
        Assert.False(eventsReadAfter429);
        Assert.False(eventsWriteAfter403);
        Assert.False(eventsReadAfter408);
        Assert.False(calendarInsertAfter503);
        Assert.True(calendarReadAfter503);
        Assert.False(breakerCounts429);
        Assert.True(breakerCounts503);
    }

    private static Polly.Retry.RetryPredicateArguments<HttpResponseMessage> RetryArguments(HttpMethod method, HttpStatusCode statusCode, bool events) =>
        new(Context(method, events), Outcome.FromResult(new HttpResponseMessage(statusCode)), attemptNumber: 0);

    private static Polly.CircuitBreaker.CircuitBreakerPredicateArguments<HttpResponseMessage> BreakerArguments(HttpStatusCode statusCode) =>
        new(Context(HttpMethod.Put, events: true), Outcome.FromResult(new HttpResponseMessage(statusCode)));

    private static ResilienceContext Context(HttpMethod method, bool events)
    {
        var request = new HttpRequestMessage(method, $"https://www.googleapis.com/calendar/v3/calendars/{(events ? "c/events" : "")}");
        if (events)
        {
            request.Options.Set(GoogleCalendarEventsClient.Repeatable, true);
        }

        var context = ResilienceContextPool.Shared.Get(Token);
        context.SetRequestMessage(request);
        return context;
    }

    // Retries without a wait. Only the attempt the fake leaves without an answer gives up after a moment; every other
    // request keeps the handler's own attempt timeout, so a slow machine does not turn it into a retry.
    private CretFlowApplication Application() => new CretFlowApplication(_directory)
        .WithGoogleCalendar(_google)
        .WithServices(services => services.ConfigureAll<HttpStandardResilienceOptions>(resilience =>
        {
            resilience.Retry.Delay = TimeSpan.Zero;
            var usual = resilience.AttemptTimeout.Timeout;
            resilience.AttemptTimeout.TimeoutGenerator = arguments => ValueTask.FromResult(
                arguments.Context.GetRequestMessage() is { } request && _google.HangsNext(request) ? TimeSpan.FromMilliseconds(500) : usual);
        }));

    // The event a call works on: a new one for an insert, one that exists for the others.
    private static async Task<GoogleEventBody> ExistingAsync(IGoogleCalendarEventsClient client, EventsCall call)
    {
        var body = Body($"synthetic-{call}-{Guid.NewGuid():N}");
        if (call != EventsCall.Insert)
        {
            Assert.IsType<GoogleEventAnswer.Written>(await client.InsertAsync(AccessToken, CalendarId, body, Token));
        }

        return body;
    }

    private async Task<GoogleEventAnswer> SendAsync(IGoogleCalendarEventsClient client, EventsCall call, GoogleEventBody body) => call switch
    {
        EventsCall.Insert => await client.InsertAsync(AccessToken, CalendarId, body, Token),
        EventsCall.Get => await client.GetAsync(AccessToken, CalendarId, body.Id, Token),
        EventsCall.Update => await client.UpdateAsync(AccessToken, CalendarId, body.Id, body, _google.Event(CalendarId, body.Id)!.ETag, Token),
        EventsCall.Delete => await client.DeleteAsync(AccessToken, CalendarId, body.Id, Token),
        EventsCall.List => await client.ListTaggedAsync(AccessToken, CalendarId, MirrorTags.FlowFilter(FlowId), Monday, Monday.AddDays(1), null, Token),
        _ => throw new System.Diagnostics.UnreachableException(),
    };

    private static GoogleEventBody Body(string source) => new()
    {
        Id = MirrorEventId.For(FlowId, source, 0),
        Title = "Contoso review",
        Start = GoogleEventTime.At(Monday.AddHours(9)),
        End = GoogleEventTime.At(Monday.AddHours(10)),
        Tags = MirrorTags.ForMirror(FlowId, source),
    };
}

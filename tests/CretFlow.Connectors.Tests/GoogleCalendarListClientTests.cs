using System.Net;
using System.Text;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Google;
using Microsoft.Extensions.Logging.Abstractions;

namespace CretFlow.Connectors.Tests;

// The Calendar API client against answers written by hand: the requests it sends, and that reading an answer, however
// malformed, never throws and never carries what Google sent.
public sealed class GoogleCalendarListClientTests
{
    private const string AccessToken = "synthetic-access-token-1";
    private const string Marker = "synthetic-unreadable-value";

    private readonly List<RecordedRequest> _requests = [];

    [Fact]
    public async Task ListOwnedCalendars_SeveralPages_FollowsThemAndKeepsOnlyCalendarsTheAccountOwns()
    {
        // Arrange
        var client = Client(
            Json(HttpStatusCode.OK, """{"items":[{"id":"alex@example.com","summary":"Alex Example","accessRole":"owner","primary":true},{"id":"shared-1","summary":"Fabrikam","accessRole":"writer"}],"nextPageToken":"page/2+"}"""),
            Json(HttpStatusCode.OK, """{"items":[{"id":"calendar-2","summary":"Contoso","accessRole":"owner"},{"id":"calendar-3","summary":"Gone","accessRole":"owner","deleted":true},{"id":"calendar-4","accessRole":"reader"}]}"""));

        // Act
        var answer = await client.ListOwnedCalendarsAsync(AccessToken, TestContext.Current.CancellationToken);

        // Assert
        var calendars = Assert.IsType<GoogleCalendarAnswer.Calendars>(answer).Items;
        Assert.Equal([new GoogleCalendar("alex@example.com", "Alex Example", Primary: true), new GoogleCalendar("calendar-2", "Contoso", Primary: false)], calendars);
        Assert.Equal(2, _requests.Count);
        Assert.Equal("https://www.googleapis.com/calendar/v3/users/me/calendarList?minAccessRole=owner&showHidden=true", _requests[0].Uri);
        Assert.Equal("https://www.googleapis.com/calendar/v3/users/me/calendarList?minAccessRole=owner&showHidden=true&pageToken=page%2F2%2B", _requests[1].Uri);
        Assert.All(_requests, request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"Bearer {AccessToken}", request.Authorization);
            Assert.DoesNotContain(AccessToken, request.Uri, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task ListOwnedCalendars_PagesWithoutEnd_IsUnavailable()
    {
        // Arrange
        var client = new GoogleCalendarListClient(new HttpClient(new Stub(_requests, _ => Json(HttpStatusCode.OK, """{"items":[],"nextPageToken":"again"}""")))
        {
            BaseAddress = GoogleCalendarApi.BaseAddress,
        }, NullLogger<GoogleCalendarListClient>.Instance);

        // Act
        var answer = await client.ListOwnedCalendarsAsync(AccessToken, TestContext.Current.CancellationToken);

        // Assert
        Assert.IsType<GoogleCalendarAnswer.Unavailable>(answer);
        Assert.Equal(50, _requests.Count);
    }

    [Fact]
    public async Task CreateCalendar_Name_PostsTheSummaryOnceAndReturnsTheCalendar()
    {
        // Arrange
        var client = Client(Json(HttpStatusCode.OK, """{"kind":"calendar#calendar","id":"created-1@group.calendar.example","summary":"Contoso"}"""));

        // Act
        var answer = await client.CreateCalendarAsync(AccessToken, "Contoso", TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(new GoogleCalendar("created-1@group.calendar.example", "Contoso", Primary: false), Assert.IsType<GoogleCalendarAnswer.Calendar>(answer).Item);
        var request = Assert.Single(_requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://www.googleapis.com/calendar/v3/calendars", request.Uri);
        Assert.Equal("""{"summary":"Contoso"}""", request.Body);
        Assert.Equal($"Bearer {AccessToken}", request.Authorization);
    }

    [Theory]
    [InlineData(CalendarAccess.Created, "https://www.googleapis.com/calendar/v3/calendars/created-1%40group.calendar.example")]
    [InlineData(CalendarAccess.Owned, "https://www.googleapis.com/calendar/v3/users/me/calendarList/created-1%40group.calendar.example")]
    public async Task GetCalendar_EachCalendarAccess_UsesTheMethodItAllowsAndAnswersNotFoundFor404(CalendarAccess calendarAccess, string expectedUri)
    {
        // Arrange
        var client = Client(
            Json(HttpStatusCode.OK, """{"id":"created-1@group.calendar.example","summary":"Contoso"}"""),
            Json(HttpStatusCode.NotFound, """{"error":{"code":404,"message":"Not Found","errors":[{"reason":"notFound"}]}}"""));

        // Act
        var found = await client.GetCalendarAsync(AccessToken, "created-1@group.calendar.example", calendarAccess, TestContext.Current.CancellationToken);
        var gone = await client.GetCalendarAsync(AccessToken, "created-1@group.calendar.example", calendarAccess, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("Contoso", Assert.IsType<GoogleCalendarAnswer.Calendar>(found).Item.Name);
        Assert.IsType<GoogleCalendarAnswer.NotFound>(gone);
        Assert.All(_requests, request => Assert.Equal(expectedUri, request.Uri));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "", true)]
    [InlineData(HttpStatusCode.Forbidden, """{"error":{"code":403,"errors":[{"reason":"rateLimitExceeded"}]}}""", true)]
    [InlineData(HttpStatusCode.Forbidden, """{"error":{"code":403,"errors":[{"reason":"userRateLimitExceeded"}]}}""", true)]
    [InlineData(HttpStatusCode.RequestTimeout, "", false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "", false)]
    [InlineData(HttpStatusCode.OK, "synthetic-unreadable-value", false)]
    public async Task CreateCalendar_RateLimitOrAnotherUnavailableAnswer_IsMarkedRateLimitedOnlyForGooglesRateLimit(HttpStatusCode statusCode, string body, bool rateLimited)
    {
        // Arrange
        var client = new GoogleCalendarListClient(new HttpClient(new Stub(_requests, _ => Json(statusCode, body))) { BaseAddress = GoogleCalendarApi.BaseAddress }, NullLogger<GoogleCalendarListClient>.Instance);

        // Act
        var answer = await client.CreateCalendarAsync(AccessToken, "Contoso", TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(rateLimited, Assert.IsType<GoogleCalendarAnswer.Unavailable>(answer).RateLimited);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":{"code":401,"errors":[{"reason":"authError"}]}}""", typeof(GoogleCalendarAnswer.Refused))]
    [InlineData(HttpStatusCode.Forbidden, """{"error":{"code":403,"errors":[{"reason":"insufficientPermissions"}]}}""", typeof(GoogleCalendarAnswer.Refused))]
    [InlineData(HttpStatusCode.Forbidden, """{"error":{"code":403,"errors":[{"reason":"rateLimitExceeded"}]}}""", typeof(GoogleCalendarAnswer.Unavailable))]
    [InlineData(HttpStatusCode.Forbidden, """{"error":{"code":403,"errors":[{"reason":"userRateLimitExceeded"}]}}""", typeof(GoogleCalendarAnswer.Unavailable))]
    [InlineData(HttpStatusCode.TooManyRequests, "", typeof(GoogleCalendarAnswer.Unavailable))]
    [InlineData(HttpStatusCode.RequestTimeout, "", typeof(GoogleCalendarAnswer.Unavailable))]
    [InlineData(HttpStatusCode.Found, "", typeof(GoogleCalendarAnswer.Unavailable))]
    [InlineData(HttpStatusCode.TemporaryRedirect, "", typeof(GoogleCalendarAnswer.Unavailable))]
    [InlineData(HttpStatusCode.PermanentRedirect, "", typeof(GoogleCalendarAnswer.Unavailable))]
    [InlineData(HttpStatusCode.ServiceUnavailable, "<html>synthetic-unreadable-value</html>", typeof(GoogleCalendarAnswer.Unavailable))]
    [InlineData(HttpStatusCode.Forbidden, "<html>synthetic-unreadable-value</html>", typeof(GoogleCalendarAnswer.Refused))]
    [InlineData(HttpStatusCode.Forbidden, """{"error":{"errors":[{"reason":"synthetic-unreadable-value with spaces"}]}}""", typeof(GoogleCalendarAnswer.Refused))]
    [InlineData(HttpStatusCode.OK, "", typeof(GoogleCalendarAnswer.Unavailable))]
    [InlineData(HttpStatusCode.OK, "synthetic-unreadable-value", typeof(GoogleCalendarAnswer.Unavailable))]
    [InlineData(HttpStatusCode.OK, """["synthetic-unreadable-value"]""", typeof(GoogleCalendarAnswer.Unavailable))]
    [InlineData(HttpStatusCode.OK, """{"items":"synthetic-unreadable-value","id":42}""", typeof(GoogleCalendarAnswer.Unavailable))]
    [InlineData(HttpStatusCode.OK, """{"items":[42,null,{"id":7,"accessRole":"owner"},{"accessRole":"owner"}],"id": }""", typeof(GoogleCalendarAnswer.Unavailable))]
    [InlineData(HttpStatusCode.OK, """{"error":null,"items":[{"id":"calendar-1","summary":["synthetic-unreadable-value"],"accessRole":"owner","primary":"yes"}]""", typeof(GoogleCalendarAnswer.Unavailable))]
    public async Task EveryCall_UnexpectedAnswer_NeverThrowsAndCarriesNothingGoogleSent(HttpStatusCode statusCode, string body, Type expected)
    {
        // Arrange
        var client = new GoogleCalendarListClient(new HttpClient(new Stub(_requests, _ => Json(statusCode, body))) { BaseAddress = GoogleCalendarApi.BaseAddress }, NullLogger<GoogleCalendarListClient>.Instance);

        // Act
        GoogleCalendarAnswer[] answers =
        [
            await client.CreateCalendarAsync(AccessToken, "Contoso", TestContext.Current.CancellationToken),
            await client.GetCalendarAsync(AccessToken, "calendar-1", CalendarAccess.Owned, TestContext.Current.CancellationToken),
        ];
        var listed = await client.ListOwnedCalendarsAsync(AccessToken, TestContext.Current.CancellationToken);

        // Assert
        Assert.All(answers, answer => Assert.IsType(expected, answer));
        Assert.True(listed is GoogleCalendarAnswer.Calendars or GoogleCalendarAnswer.Refused or GoogleCalendarAnswer.Unavailable);
        Assert.All(answers.Append(listed), answer =>
        {
            Assert.DoesNotContain(Marker, answer.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(AccessToken, answer.ToString(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task EveryCall_ConnectionFailureOrTimeout_IsUnavailableWithoutTheExceptionsMessage()
    {
        // Arrange
        var failures = new Queue<Exception>([new HttpRequestException(Marker), new TaskCanceledException(Marker), new InvalidOperationException(Marker)]);
        var client = new GoogleCalendarListClient(new HttpClient(new Stub(_requests, _ => throw failures.Dequeue())) { BaseAddress = GoogleCalendarApi.BaseAddress }, NullLogger<GoogleCalendarListClient>.Instance);

        // Act
        GoogleCalendarAnswer[] answers =
        [
            await client.ListOwnedCalendarsAsync(AccessToken, TestContext.Current.CancellationToken),
            await client.CreateCalendarAsync(AccessToken, "Contoso", TestContext.Current.CancellationToken),
            await client.GetCalendarAsync(AccessToken, "calendar-1", CalendarAccess.Created, TestContext.Current.CancellationToken),
        ];

        // Assert
        Assert.All(answers, answer => Assert.DoesNotContain(Marker, Assert.IsType<GoogleCalendarAnswer.Unavailable>(answer).Cause, StringComparison.Ordinal));
    }

    private GoogleCalendarListClient Client(params HttpResponseMessage[] responses)
    {
        var queue = new Queue<HttpResponseMessage>(responses);
        return new GoogleCalendarListClient(new HttpClient(new Stub(_requests, _ => queue.Dequeue())) { BaseAddress = GoogleCalendarApi.BaseAddress }, NullLogger<GoogleCalendarListClient>.Instance);
    }

    private static HttpResponseMessage Json(HttpStatusCode statusCode, string body) =>
        new(statusCode) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed record RecordedRequest(HttpMethod Method, string Uri, string? Authorization, string? Body);

    private sealed class Stub(List<RecordedRequest> requests, Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        private readonly List<RecordedRequest> _recorded = requests;
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _answer = answer;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            _recorded.Add(new RecordedRequest(request.Method, request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString(), body));
            return _answer(request);
        }
    }
}

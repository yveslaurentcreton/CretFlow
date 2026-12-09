using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CretFlow.Api.Connections;
using CretFlow.Api.Data;
using CretFlow.Connectors.Authorization;
using CretFlow.Connectors.Google;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace CretFlow.Api.Tests;

// The target calendar of a Google connection through the edge, against fakes of Google's token endpoint and Calendar
// API (REQ-014, REQ-056): the owned list, a created calendar, the choice of the target, the saves that lose to another
// writer of the connection, and what each endpoint answers when the connection or Google cannot serve it.
public sealed class GoogleCalendarTests : IDisposable
{
    private const string PrimaryId = "alex@example.com";
    private const string OwnedId = "owned-1@group.calendar.example";
    private const string SharedId = "shared-1@group.calendar.example";

    private readonly TestDirectory _directory = new();
    private readonly FakeTokenEndpoint _tokenEndpoint = GoogleAuthorizationTests.Google();
    private readonly FakeGoogleCalendar _calendar = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly Interference _interference = new();

    public GoogleCalendarTests()
    {
        _calendar.AcceptsToken = token => _tokenEndpoint.IssuedAndReceivedValues.Contains(token);
        _calendar.Add(SharedId, "Fabrikam", "writer");
        _calendar.Add(OwnedId, "Contoso", "owner");
        _calendar.Add("reader-1@group.calendar.example", "Northwind Traders", "reader");
        _calendar.Add(PrimaryId, "Alex Example", "owner", primary: true);
    }

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task List_OwnedAccess_ListsTheOwnedCalendarsOverEveryPageAndNotOneSharedAsWriter()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser, "owned");
        _calendar.PageSize = 1;

        // Act
        var calendars = await CalendarsAsync(browser, connectionId);

        // Assert
        Assert.Equal([PrimaryId, OwnedId], calendars.Select(calendar => calendar.GetProperty("id").GetString()));
        Assert.Equal(["Alex Example", "Contoso"], calendars.Select(calendar => calendar.GetProperty("name").GetString()));
        Assert.Equal([true, false], calendars.Select(calendar => calendar.GetProperty("primary").GetBoolean()));
        var lists = _calendar.Requests.Where(request => request.Method == HttpMethod.Get).ToList();
        Assert.True(lists.Count >= 2, "The list was not read page by page.");
        Assert.All(lists, request =>
        {
            Assert.Equal("www.googleapis.com", request.Address.Host);
            Assert.Contains("minAccessRole=owner", request.Address.Query, StringComparison.Ordinal);
            Assert.StartsWith("Bearer synthetic-access-token-", request.Authorization, StringComparison.Ordinal);
            Assert.DoesNotContain("synthetic-access-token", request.Address.AbsoluteUri, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Create_CreatedAccessWithTheNameContoso_CreatesItAtGoogleListsItAndMakesItTheTarget()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser, "created");

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/connections/{connectionId}/calendars", new { name = " Contoso " });

        // Assert
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var calendarId = created.GetProperty("id").GetString();
        Assert.Equal("Contoso", created.GetProperty("name").GetString());
        AssertOneCreatedCalendar("Contoso", calendarId);
        var listed = Assert.Single(await CalendarsAsync(browser, connectionId));
        Assert.Equal(calendarId, listed.GetProperty("id").GetString());
        Assert.True(listed.GetProperty("target").GetBoolean());
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal(calendarId, connection.GetProperty("targetCalendarId").GetString());
        Assert.Equal("Contoso", connection.GetProperty("targetCalendarName").GetString());
        var insert = Assert.Single(_calendar.Requests, request => request.Method == HttpMethod.Post);
        Assert.Equal("""{"summary":"Contoso"}""", insert.Body);
    }

    [Fact]
    public async Task Create_TokenRefreshSavesTheConnectionBetweenTheInsertAndTheSave_StoresTheSameCalendarOnce()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser, "created");
        var source = application.Services.GetRequiredService<IAccessTokenSource>();
        _calendar.AfterInsert = async () =>
        {
            _calendar.AfterInsert = null;
            _clock.Advance(TimeSpan.FromHours(1));
            Assert.IsType<AccessTokenResult.Issued>(await source.GetAccessTokenAsync(connectionId, CancellationToken.None));
        };

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/connections/{connectionId}/calendars", new { name = "Contoso" });

        // Assert
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(["authorization_code", "refresh_token"], _tokenEndpoint.Requests.Select(request => request.GrantType));
        var calendarId = (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("id").GetString();
        AssertOneCreatedCalendar("Contoso", calendarId);
        Assert.Single(_calendar.Requests, request => request.Method == HttpMethod.Post);
        var listed = Assert.Single(await CalendarsAsync(browser, connectionId));
        Assert.Equal(calendarId, listed.GetProperty("id").GetString());
        Assert.True(listed.GetProperty("target").GetBoolean());
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal(calendarId, connection.GetProperty("targetCalendarId").GetString());
        Assert.NotEqual(JsonValueKind.Null, connection.GetProperty("lastRefreshAt").ValueKind);
    }

    [Fact]
    public async Task Create_ConnectionRemovedBetweenTheInsertAndTheSave_AnswersNotFoundAndLogsTheCalendarsIdOnly()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser, "created", label: "Northwind Traders");
        _calendar.AfterInsert = async () =>
        {
            _calendar.AfterInsert = null;
            Assert.Equal(HttpStatusCode.NoContent, await browser.StatusAsync(HttpMethod.Delete, $"/api/connections/{connectionId}"));
        };

        // Act
        var status = await browser.StatusAsync(HttpMethod.Post, $"/api/connections/{connectionId}/calendars", new { name = "Contoso" });

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, status);
        var created = AssertOneCreatedCalendar("Contoso", calendarId: null);
        Assert.Single(_calendar.Requests, request => request.Method == HttpMethod.Post);
        Assert.Contains(application.Logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains(created.Id, StringComparison.Ordinal) && entry.Message.Contains(connectionId.ToString(), StringComparison.Ordinal));
        Assert.DoesNotContain(application.Logs.Entries, entry => entry.Message.Contains("Contoso", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Create_BrowserLeavesWhileGoogleHoldsTheInsertsAnswer_StoresTheCalendarAllTheSame()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser, "created");
        var inserted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _calendar.AfterInsert = async () =>
        {
            _calendar.AfterInsert = null;
            inserted.SetResult();
            await release.Task;
        };
        using var leaving = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        // Act
        var request = browser.SendAsync(HttpMethod.Post, $"/api/connections/{connectionId}/calendars", new { name = "Contoso" }, leaving.Token);
        await inserted.Task.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        // Cancelling aborts the request at the server before Google's answer is released; the test server finishes
        // the client's task only once the server is done.
        await leaving.CancelAsync();
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken));
        var stored = await WaitForAsync(() => application.Logs.Entries.Any(entry => entry.Message.Contains("made its target", StringComparison.Ordinal) || entry.Level >= LogLevel.Warning && entry.Message.Contains("created-1@", StringComparison.Ordinal)));

        // Assert
        Assert.True(stored, "The use case did not finish after the browser left.");
        var created = AssertOneCreatedCalendar("Contoso", calendarId: null);
        var listed = Assert.Single(await CalendarsAsync(browser, connectionId));
        Assert.Equal(created.Id, listed.GetProperty("id").GetString());
        Assert.True(listed.GetProperty("target").GetBoolean());
        Assert.Single(_calendar.Requests, request => request.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task Create_SaveFailsAfterTheInsert_LogsTheCalendarsIdAndAnswersThatGoogleCreatedIt()
    {
        // Arrange
        using var application = Application().WithServices(services =>
            services.AddScoped<IUnitOfWork>(provider => new InterferedUnitOfWork(provider.GetRequiredService<CretFlowDbContext>(), _interference, _directory)));
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser, "created");
        _interference.FailNextSave = true;

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/connections/{connectionId}/calendars", new { name = "Contoso" });

        // Assert
        var created = AssertOneCreatedCalendar("Contoso", calendarId: null);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Contains("Google created the calendar", problem.GetProperty("title").GetString(), StringComparison.Ordinal);
        Assert.True(problem.GetProperty("calendarCreated").GetBoolean());
        Assert.Equal(created.Id, problem.GetProperty("calendarId").GetString());
        var entry = Assert.Single(application.Logs.Entries, entry => entry.Level >= LogLevel.Warning && entry.Message.Contains(created.Id, StringComparison.Ordinal));
        Assert.Contains(connectionId.ToString(), entry.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(DbUpdateException), entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(application.Logs.Entries, entry => entry.Message.Contains("synthetic database failure", StringComparison.OrdinalIgnoreCase) || entry.Message.Contains("Contoso", StringComparison.Ordinal));
        Assert.Empty(await CalendarsAsync(browser, connectionId));
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, "")]
    [InlineData(HttpStatusCode.InternalServerError, "")]
    [InlineData(HttpStatusCode.OK, "not json")]
    public async Task Create_InsertSentWithoutAUsableAnswer_IsSentOnceAndSaysTheCalendarMayExist(HttpStatusCode statusCode, string body)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser, "created");
        _calendar.AnswerNext(statusCode, body);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/connections/{connectionId}/calendars", new { name = "Contoso" });

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.True(problem.GetProperty("calendarMayExist").GetBoolean());
        Assert.Contains("Google Calendar", problem.GetProperty("title").GetString(), StringComparison.Ordinal);
        Assert.Single(_calendar.Requests, request => request.Method == HttpMethod.Post);
        Assert.Contains(application.Logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("may have created", StringComparison.Ordinal) && entry.Message.Contains(connectionId.ToString(), StringComparison.Ordinal));
        Assert.Empty(await CalendarsAsync(browser, connectionId));
    }

    [Fact]
    public async Task Create_NoAccessTokenForNow_SendsNothingAndAnswersTryAgain()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser, "created");
        _clock.Advance(TimeSpan.FromHours(1));
        for (var i = 0; i < 4; i++)
        {
            _tokenEndpoint.AnswerNext(HttpStatusCode.ServiceUnavailable);
        }

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/connections/{connectionId}/calendars", new { name = "Contoso" });

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        AssertTryAgain(await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken));
        Assert.Empty(_calendar.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "")]
    [InlineData(HttpStatusCode.Forbidden, """{"error":{"code":403,"errors":[{"reason":"rateLimitExceeded"}]}}""")]
    [InlineData(HttpStatusCode.Forbidden, """{"error":{"code":403,"errors":[{"reason":"userRateLimitExceeded"}]}}""")]
    public async Task Create_InsertRefusedForARateLimit_AnswersTryAgain(HttpStatusCode statusCode, string body)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser, "created");
        _calendar.AnswerNext(statusCode, body);

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/connections/{connectionId}/calendars", new { name = "Contoso" });

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        AssertTryAgain(await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken));
        Assert.Single(_calendar.Requests, request => request.Method == HttpMethod.Post);
    }

    [Fact]
    public async Task List_ReadAnsweredWithA503_IsRetried()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser, "owned");
        _calendar.AnswerNext(HttpStatusCode.ServiceUnavailable, "");

        // Act
        var calendars = await CalendarsAsync(browser, connectionId);

        // Assert
        Assert.Equal(2, calendars.Count);
        Assert.Equal(2, _calendar.Requests.Count);
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("   ", 1)]
    [InlineData(null, 1)]
    [InlineData("x", 101)]
    public async Task Create_NameThatIsEmptyOrTooLong_IsRefusedOnTheNameWithoutCallingGoogle(string? name, int repeat)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser, "created");

        // Act
        using var response = await browser.SendAsync(HttpMethod.Post, $"/api/connections/{connectionId}/calendars", new { name = name is null ? null : string.Concat(Enumerable.Repeat(name, repeat)) });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("errors").TryGetProperty("name", out _));
        Assert.Empty(_calendar.Requests);
    }

    [Fact]
    public async Task ChooseTarget_OwnedCalendarOrOneOnlyShared_IsChosenOrRefused()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser, "owned");

        // Act
        var shared = await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{connectionId}/target-calendar", new { calendarId = SharedId });
        var owned = await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{connectionId}/target-calendar", new { calendarId = OwnedId });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, shared);
        Assert.Equal(HttpStatusCode.NoContent, owned);
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal(OwnedId, connection.GetProperty("targetCalendarId").GetString());
        Assert.Equal("Contoso", connection.GetProperty("targetCalendarName").GetString());
        Assert.True((await CalendarsAsync(browser, connectionId)).Single(calendar => calendar.GetProperty("id").GetString() == OwnedId).GetProperty("target").GetBoolean());
    }

    [Fact]
    public async Task ChooseTarget_CreatedAccess_AcceptsOnlyACalendarCretFlowCreated()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser, "created");
        using var first = await browser.SendAsync(HttpMethod.Post, $"/api/connections/{connectionId}/calendars", new { name = "Contoso" });
        var firstId = (await first.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.Created, await browser.StatusAsync(HttpMethod.Post, $"/api/connections/{connectionId}/calendars", new { name = "Fabrikam" }));

        // Act
        var notCreated = await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{connectionId}/target-calendar", new { calendarId = OwnedId });
        var created = await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{connectionId}/target-calendar", new { calendarId = firstId });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, notCreated);
        Assert.Equal(HttpStatusCode.NoContent, created);
        var connection = await OAuthFlow.ConnectionAsync(browser, connectionId);
        Assert.Equal(firstId, connection.GetProperty("targetCalendarId").GetString());
        Assert.Equal("Contoso", connection.GetProperty("targetCalendarName").GetString());
        Assert.Equal(["Contoso", "Fabrikam"], (await CalendarsAsync(browser, connectionId)).Select(calendar => calendar.GetProperty("name").GetString()));
    }

    [Fact]
    public async Task ChooseTarget_ConnectionSavedByAnotherWriterOnceOrTwice_IsChosenOnFreshDataOrAnswersConflict()
    {
        // Arrange
        using var application = Application().WithServices(services =>
            services.AddScoped<IUnitOfWork>(provider => new InterferedUnitOfWork(provider.GetRequiredService<CretFlowDbContext>(), _interference, _directory)));
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser, "owned");

        // Act
        _interference.Remaining = 1;
        var onRetry = await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{connectionId}/target-calendar", new { calendarId = OwnedId });
        var afterRetry = (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("targetCalendarId").GetString();
        _interference.Remaining = 2;
        var conflict = await browser.StatusAsync(HttpMethod.Put, $"/api/connections/{connectionId}/target-calendar", new { calendarId = PrimaryId });

        // Assert
        Assert.Equal(HttpStatusCode.NoContent, onRetry);
        Assert.Equal(OwnedId, afterRetry);
        Assert.Equal(HttpStatusCode.Conflict, conflict);
        Assert.Equal(OwnedId, (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("targetCalendarId").GetString());
    }

    [Fact]
    public async Task EveryCalendarEndpoint_PendingConnection_AnswersConflictWithoutCallingGoogle()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await GoogleAuthorizationTests.CreateAsync(browser, _tokenEndpoint, calendarAccess: "created");

        // Act
        var answers = await AllEndpointsAsync(browser, connectionId);

        // Assert
        Assert.All(answers, answer =>
        {
            Assert.Equal(HttpStatusCode.Conflict, answer.Status);
            Assert.Equal("pending", answer.Problem.GetProperty("state").GetString());
        });
        Assert.Empty(_calendar.Requests);
        Assert.Equal(0, _tokenEndpoint.RequestCount);
    }

    [Fact]
    public async Task EveryCalendarEndpoint_ConnectionThatNeedsReauthorization_AnswersConflictWithTheReason()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser, "owned");
        await using (var scope = application.Services.CreateAsyncScope())
        {
            var connection = await scope.ServiceProvider.GetRequiredService<IConnectionRepository>().FindAsync(connectionId, TestContext.Current.CancellationToken);
            Assert.IsType<ConnectionChange.Applied>(connection!.RequireReauthorization(ReauthorizationReason.GrantRejected, "invalid_grant"));
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Act
        var answers = await AllEndpointsAsync(browser, connectionId);

        // Assert
        Assert.All(answers, answer =>
        {
            Assert.Equal(HttpStatusCode.Conflict, answer.Status);
            Assert.Equal("reauthorizationRequired", answer.Problem.GetProperty("state").GetString());
            Assert.Equal("grantRejected", answer.Problem.GetProperty("reason").GetString());
        });
        Assert.Empty(_calendar.Requests);
    }

    [Fact]
    public async Task List_TokenEndpointUnavailable_AnswersServiceUnavailableAndLeavesTheConnection()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser, "owned");
        _clock.Advance(TimeSpan.FromHours(1));
        for (var i = 0; i < 4; i++)
        {
            _tokenEndpoint.AnswerNext(HttpStatusCode.ServiceUnavailable);
        }

        // Act
        var status = await browser.StatusAsync(HttpMethod.Get, $"/api/connections/{connectionId}/calendars");

        // Assert
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Empty(_calendar.Requests);
        Assert.Equal("connected", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task List_GoogleRefusesTheAccessToken_AnswersBadGatewayAndTheNextRequestRefreshesTheToken()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser, "owned");
        _calendar.AnswerNext(HttpStatusCode.Unauthorized, """{"error":{"code":401,"errors":[{"reason":"authError"}]}}""");

        // Act
        var refused = await browser.StatusAsync(HttpMethod.Get, $"/api/connections/{connectionId}/calendars");
        var next = await browser.StatusAsync(HttpMethod.Get, $"/api/connections/{connectionId}/calendars");

        // Assert
        Assert.Equal(HttpStatusCode.BadGateway, refused);
        Assert.Equal(HttpStatusCode.OK, next);
        Assert.Equal(["authorization_code", "refresh_token"], _tokenEndpoint.Requests.Select(request => request.GrantType));
        Assert.NotEqual(_calendar.Requests[0].Authorization, _calendar.Requests[1].Authorization);
        Assert.Equal("connected", (await OAuthFlow.ConnectionAsync(browser, connectionId)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task EveryCalendarEndpoint_UnknownOrMicrosoftConnection_AnswersNotFound()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var microsoftId = await ConnectionSeed.ConnectedAsync(application, "Fabrikam", "synthetic-refresh-token-9", "synthetic-client-secret-9");

        // Act
        var answers = (await AllEndpointsAsync(browser, microsoftId)).Concat(await AllEndpointsAsync(browser, Guid.NewGuid()));

        // Assert
        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NotFound, answer.Status));
    }

    [Fact]
    public async Task Create_OwnedAccess_AnswersConflictWithoutCallingGoogle()
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser, "owned");

        // Act
        var status = await browser.StatusAsync(HttpMethod.Post, $"/api/connections/{connectionId}/calendars", new { name = "Contoso" });

        // Assert
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.DoesNotContain(_calendar.Requests, request => request.Method == HttpMethod.Post);
    }

    [Theory]
    [InlineData(CalendarAccess.Created)]
    [InlineData(CalendarAccess.Owned)]
    public async Task ReadCalendar_CalendarTheFakeDeleted_IsNotFound(CalendarAccess calendarAccess)
    {
        // Arrange
        using var application = Application();
        using var browser = await Browser.WithOwnerAsync(application);
        var connectionId = await ConnectedAsync(browser, calendarAccess == CalendarAccess.Created ? "created" : "owned");
        var token = Assert.IsType<AccessTokenResult.Issued>(await application.Services.GetRequiredService<IAccessTokenSource>().GetAccessTokenAsync(connectionId, TestContext.Current.CancellationToken));
        var client = application.Services.GetRequiredService<IGoogleCalendarListClient>();

        // Act
        var before = await client.GetCalendarAsync(token.AccessToken, OwnedId, calendarAccess, TestContext.Current.CancellationToken);
        _calendar.Delete(OwnedId);
        var after = await client.GetCalendarAsync(token.AccessToken, OwnedId, calendarAccess, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("Contoso", Assert.IsType<GoogleCalendarAnswer.Calendar>(before).Item.Name);
        Assert.IsType<GoogleCalendarAnswer.NotFound>(after);
        var expectedPath = calendarAccess == CalendarAccess.Created ? "/calendar/v3/calendars/" : "/calendar/v3/users/me/calendarList/";
        Assert.All(_calendar.Requests, request => Assert.StartsWith(expectedPath, request.Address.AbsolutePath, StringComparison.Ordinal));
    }

    private CretFlowApplication Application() =>
        new CretFlowApplication(_directory).WithTokenEndpoint(_tokenEndpoint).WithGoogleCalendar(_calendar).WithTimeProvider(_clock);

    private async Task<Guid> ConnectedAsync(Browser browser, string calendarAccess, string label = "Contoso")
    {
        var connectionId = await GoogleAuthorizationTests.CreateAsync(browser, _tokenEndpoint, label: label, calendarAccess: calendarAccess);
        var (authorization, redirect) = await GoogleAuthorizationTests.AuthorizeAsync(browser, _tokenEndpoint, connectionId);
        redirect.Dispose();
        Assert.Equal("completed", (await OAuthFlow.OutcomeAsync(browser, connectionId, authorization.AuthorizationId)).GetProperty("status").GetString());
        return connectionId;
    }

    private FakeCalendar AssertOneCreatedCalendar(string name, string? calendarId)
    {
        var created = Assert.Single(_calendar.Calendars, calendar => calendar.Id.StartsWith("created-", StringComparison.Ordinal));
        Assert.Equal(name, created.Summary);
        if (calendarId is not null)
        {
            Assert.Equal(calendarId, created.Id);
        }

        return created;
    }

    private static async Task<List<JsonElement>> CalendarsAsync(Browser browser, Guid connectionId)
    {
        using var response = await browser.SendAsync(HttpMethod.Get, $"/api/connections/{connectionId}/calendars");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("calendars").EnumerateArray().ToList();
    }

    private static async Task<List<(HttpStatusCode Status, JsonElement Problem)>> AllEndpointsAsync(Browser browser, Guid connectionId)
    {
        var answers = new List<(HttpStatusCode, JsonElement)>();
        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Get, "calendars", null),
            (HttpMethod.Post, "calendars", new { name = "Contoso" }),
            (HttpMethod.Put, "target-calendar", new { calendarId = OwnedId }),
        })
        {
            using var response = await browser.SendAsync(method, $"/api/connections/{connectionId}/{path}", body);
            var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            answers.Add((response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone()));
        }

        return answers;
    }

    private static void AssertTryAgain(JsonElement problem)
    {
        Assert.Equal("Google cannot be reached right now. Try again in a moment.", problem.GetProperty("title").GetString());
        Assert.False(problem.TryGetProperty("calendarMayExist", out _));
    }

    private static async Task<bool> WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        return true;
    }

    private sealed class Interference
    {
        public int Remaining { get; set; }

        // The next save fails as a database error would, before anything is written.
        public bool FailNextSave { get; set; }
    }

    // Before each of the next saves, another writer saves every connection, as a refresh or a re-authorization would.
    private sealed class InterferedUnitOfWork(IUnitOfWork database, Interference interference, TestDirectory directory) : IUnitOfWork
    {
        private readonly IUnitOfWork _database = database;
        private readonly Interference _interference = interference;
        private readonly TestDirectory _directory = directory;

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            if (_interference.FailNextSave)
            {
                _interference.FailNextSave = false;
                throw new DbUpdateException("A synthetic database failure.");
            }

            if (_interference.Remaining > 0)
            {
                _interference.Remaining--;
                using var connection = SqliteFile.Open(_directory.DatabasePath);
                using var command = connection.CreateCommand();
                command.CommandText = "UPDATE Connections SET Version = Version + 1";
                command.ExecuteNonQuery();
            }

            return _database.SaveChangesAsync(cancellationToken);
        }

        public void DiscardChanges() => _database.DiscardChanges();
    }
}

using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace CretFlow.Api.Tests;

public sealed class LoggingTests : IDisposable
{
    private const string SyntheticToken = "synthetic-token-4f2a9c";
    private const string SyntheticSubject = "Contoso quarterly review with Alex Example";

    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void ConsoleLogging_Configured_WritesJson()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);

        // Act
        var console = application.Services.GetRequiredService<IOptions<ConsoleLoggerOptions>>().Value;

        // Assert
        Assert.Equal(ConsoleFormatterNames.Json, console.FormatterName);
    }

    [Fact]
    public async Task Logs_TrafficWithSyntheticTokensAndContent_ContainNeither()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory)
            .WithServices(services => services.ConfigureHttpClientDefaults(http =>
                http.ConfigurePrimaryHttpMessageHandler(() => new ProviderStub())));
        using var client = application.CreateClient();
        using var incoming = new HttpRequestMessage(HttpMethod.Get, new Uri($"/readyz?code={SyntheticToken}&state={SyntheticToken}", UriKind.Relative));
        incoming.Headers.Authorization = new AuthenticationHeaderValue("Bearer", SyntheticToken);
        var httpClientFactory = application.Services.GetRequiredService<IHttpClientFactory>();
        using var outgoingClient = httpClientFactory.CreateClient("provider");
        using var outgoing = new HttpRequestMessage(HttpMethod.Get, new Uri($"https://graph.contoso.example/v1.0/me/calendarView/delta?$deltatoken={SyntheticToken}"));
        outgoing.Headers.Authorization = new AuthenticationHeaderValue("Bearer", SyntheticToken);

        // Act
        using var incomingResponse = await client.SendAsync(incoming, TestContext.Current.CancellationToken);
        using var outgoingResponse = await outgoingClient.SendAsync(outgoing, TestContext.Current.CancellationToken);
        await outgoingResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        // Assert
        var logs = application.Logs.Entries;
        Assert.Contains(logs, entry => entry.Message.Contains("graph.contoso.example/v1.0/me/calendarView/delta", StringComparison.Ordinal));
        Assert.DoesNotContain(logs, entry => entry.Message.Contains(SyntheticToken, StringComparison.Ordinal));
        Assert.DoesNotContain(logs, entry => entry.Message.Contains(SyntheticSubject, StringComparison.Ordinal));
    }

    private sealed class ProviderStub : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"value":[{"subject":"{{SyntheticSubject}}"}],"@odata.deltaLink":"https://graph.contoso.example/delta?$deltatoken={{SyntheticToken}}"}"""),
            });
    }
}

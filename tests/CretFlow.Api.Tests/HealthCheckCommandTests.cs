using System.Net;

namespace CretFlow.Api.Tests;

public sealed class HealthCheckCommandTests : IDisposable
{
    private readonly TestDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task RunAsync_ApplicationRunning_ReturnsZero()
    {
        // Arrange
        using var application = new CretFlowApplication(_directory);
        using var client = application.CreateClient();
        using var output = new StringWriter();

        // Act
        var exitCode = await HealthCheckCommand.RunAsync(client, new Uri(client.BaseAddress!, "/healthz"), output, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(0, exitCode);
        Assert.Empty(output.ToString());
    }

    [Fact]
    public async Task RunAsync_ErrorStatus_ReturnsOneNamingTheStatus()
    {
        // Arrange
        using var client = new HttpClient(new AnsweringHandler(() => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        using var output = new StringWriter();

        // Act
        var exitCode = await HealthCheckCommand.RunAsync(client, HealthCheckCommand.HealthUrl(null), output, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(1, exitCode);
        Assert.Contains("answered 503", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_NothingListening_ReturnsOne()
    {
        // Arrange
        using var client = new HttpClient(new AnsweringHandler(() => throw new HttpRequestException("Connection refused")));
        using var output = new StringWriter();

        // Act
        var exitCode = await HealthCheckCommand.RunAsync(client, HealthCheckCommand.HealthUrl(null), output, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(1, exitCode);
        Assert.Contains("did not answer", output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "http://127.0.0.1:8080/healthz")]
    [InlineData("", "http://127.0.0.1:8080/healthz")]
    [InlineData("9090", "http://127.0.0.1:9090/healthz")]
    [InlineData("9090;9091", "http://127.0.0.1:9090/healthz")]
    public void HealthUrl_HttpPorts_AsksTheFirstPort(string? httpPorts, string expected)
    {
        // Act
        var url = HealthCheckCommand.HealthUrl(httpPorts);

        // Assert
        Assert.Equal(new Uri(expected), url);
    }

    private sealed class AnsweringHandler(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        private readonly Func<HttpResponseMessage> _answer = answer;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_answer());
    }
}

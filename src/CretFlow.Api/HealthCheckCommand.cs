namespace CretFlow.Api;

// The container's health check. The chiseled image has no shell and no curl, so the application asks itself.
internal static class HealthCheckCommand
{
    public const string Name = "healthcheck";
    public const string PortsVariable = "ASPNETCORE_HTTP_PORTS";
    private const string DefaultPort = "8080";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    public static async Task<int> RunAsync(string? httpPorts, CancellationToken cancellationToken)
    {
        using var client = new HttpClient { Timeout = Timeout };
        return await RunAsync(client, HealthUrl(httpPorts), Console.Out, cancellationToken);
    }

    public static async Task<int> RunAsync(HttpClient client, Uri healthUrl, TextWriter output, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.GetAsync(healthUrl, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return 0;
            }

            await output.WriteLineAsync($"{healthUrl} answered {(int)response.StatusCode}.");
            return 1;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            await output.WriteLineAsync($"{healthUrl} did not answer: {exception.Message}");
            return 1;
        }
    }

    // ASPNETCORE_HTTP_PORTS holds one or more ports separated by semicolons; the first one is asked.
    public static Uri HealthUrl(string? httpPorts)
    {
        var ports = (httpPorts ?? "").Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var port = ports.Length > 0 ? ports[0] : DefaultPort;
        return new Uri($"http://127.0.0.1:{port}/healthz");
    }
}

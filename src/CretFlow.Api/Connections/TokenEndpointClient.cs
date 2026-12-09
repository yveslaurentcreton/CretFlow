using System.Globalization;
using System.Net;
using System.Text.Json;
using CretFlow.Connectors.Authorization;

namespace CretFlow.Api.Connections;

// Sends a token request to a provider's token endpoint and reads its answer. The parameters, which carry codes,
// verifiers, secrets and refresh tokens, go only into the form body of a POST to an allowed HTTPS host.
internal interface ITokenEndpointClient
{
    Task<TokenEndpointAnswer> RequestAsync(TokenEndpointRequest request, CancellationToken cancellationToken);
}

internal sealed class TokenEndpointRequest
{
    public required Uri TokenEndpoint { get; init; }

    public required IReadOnlyList<KeyValuePair<string, string>> Parameters { get; init; }

    // A code redemption is sent once; a refresh may be repeated after a transient failure.
    public required bool SendOnce { get; init; }
}

internal abstract record TokenEndpointAnswer
{
    private TokenEndpointAnswer()
    {
    }

    public sealed record Issued(TokenResponse Response) : TokenEndpointAnswer;

    // An OAuth error response that a repetition would only repeat; only such a response is refused for good.
    public sealed record Refused(ProviderError Error) : TokenEndpointAnswer;

    // A timeout, a connection failure, 5xx, 429, any other failure without an OAuth error body (a 408, or a proxy's
    // 403 or 404), or the OAuth errors temporarily_unavailable and server_error.
    // Cause names which, for the logs and the owner; Error is set when the provider answered with an OAuth error.
    public sealed record Unavailable(string Cause, ProviderError? Error) : TokenEndpointAnswer;

    // The profile named an endpoint outside the token hosts; nothing was sent.
    public sealed record EndpointNotAllowed : TokenEndpointAnswer;
}

internal sealed partial class TokenEndpointClient(IHttpClientFactory httpClientFactory, ILogger<TokenEndpointClient> logger) : ITokenEndpointClient
{
    private readonly IHttpClientFactory _httpClientFactory = httpClientFactory;
    private readonly ILogger<TokenEndpointClient> _logger = logger;

    public async Task<TokenEndpointAnswer> RequestAsync(TokenEndpointRequest request, CancellationToken cancellationToken)
    {
        if (ProviderHttpClients.TokenClientName(request.TokenEndpoint) is not { } clientName)
        {
            LogEndpointNotAllowed(_logger, request.TokenEndpoint.IdnHost);
            return new TokenEndpointAnswer.EndpointNotAllowed();
        }

        using var message = new HttpRequestMessage(HttpMethod.Post, request.TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(request.Parameters),
        };
        message.Options.Set(ProviderHttpClients.SendOnce, request.SendOnce);
        var client = _httpClientFactory.CreateClient(clientName);
        try
        {
            using var response = await client.SendAsync(message, cancellationToken);
            var answer = await TokenEndpointAnswers.ReadAsync(response, cancellationToken);
            LogAnswer(answer, request.TokenEndpoint, response.StatusCode);
            return answer;
        }
        catch (Exception exception) when (IsTransient(exception, cancellationToken))
        {
            LogUnreachable(_logger, request.TokenEndpoint.IdnHost, request.TokenEndpoint.AbsolutePath, exception.GetType().Name);
            return new TokenEndpointAnswer.Unavailable(exception is HttpRequestException ? "connection failure" : "timeout", Error: null);
        }
    }

    // The exception's message is not logged: it is the platform's, and nothing guarantees what it quotes.
    private static bool IsTransient(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or Polly.ExecutionRejectedException
        || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    private void LogAnswer(TokenEndpointAnswer answer, Uri tokenEndpoint, HttpStatusCode statusCode)
    {
        switch (answer)
        {
            case TokenEndpointAnswer.Refused refused:
                LogRefused(_logger, tokenEndpoint.IdnHost, tokenEndpoint.AbsolutePath, (int)statusCode, refused.Error.Error);
                break;
            case TokenEndpointAnswer.Unavailable unavailable:
                LogUnavailable(_logger, tokenEndpoint.IdnHost, tokenEndpoint.AbsolutePath, (int)statusCode, unavailable.Cause);
                break;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A token request to {Host} was not sent: the host is not one of CretFlow's token hosts")]
    private static partial void LogEndpointNotAllowed(ILogger logger, string host);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The token endpoint {Host}{Path} refused the request with {StatusCode} {Error}")]
    private static partial void LogRefused(ILogger logger, string host, string path, int statusCode, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The token endpoint {Host}{Path} is unavailable: {StatusCode}, {Cause}")]
    private static partial void LogUnavailable(ILogger logger, string host, string path, int statusCode, string cause);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The token endpoint {Host}{Path} could not be reached: {Failure}")]
    private static partial void LogUnreachable(ILogger logger, string host, string path, string failure);
}

// Reads a token endpoint's answer as RFC 6749 describes it: a JSON token response on success, a JSON error otherwise.
internal static class TokenEndpointAnswers
{
    private static readonly HashSet<string> TransientErrors = new(StringComparer.Ordinal) { "temporarily_unavailable", "server_error" };

    public static async Task<TokenEndpointAnswer> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var statusCode = (int)response.StatusCode;
        if (response.IsSuccessStatusCode)
        {
            return ReadTokenResponse(body) is { } tokenResponse
                ? new TokenEndpointAnswer.Issued(tokenResponse)
                : new TokenEndpointAnswer.Unavailable($"HTTP {statusCode} without a token", Error: null);
        }

        var error = ReadError(body);
        if (statusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return new TokenEndpointAnswer.Unavailable($"HTTP {statusCode}", error);
        }

        // Only an OAuth error response (RFC 6749, section 5.2) can refuse for good. Any other failure, such as a 408, or a
        // 403 or 404 with a page or no body from a proxy or filter on the way, is transient.
        if (error is null)
        {
            return new TokenEndpointAnswer.Unavailable($"HTTP {statusCode} without an OAuth error", Error: null);
        }

        return TransientErrors.Contains(error.Error)
            ? new TokenEndpointAnswer.Unavailable(error.Error, error)
            : new TokenEndpointAnswer.Refused(error);
    }

    // For the retry: buffers the body, so the answer can still be read when it is not retried.
    public static async ValueTask<bool> IsTransientErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return false;
        }

        await response.Content.LoadIntoBufferAsync(cancellationToken);
        var error = ReadError(await response.Content.ReadAsStringAsync(cancellationToken));
        return error is not null && TransientErrors.Contains(error.Error);
    }

    private static TokenResponse? ReadTokenResponse(string body)
    {
        if (ParseObject(body) is not { } root || String(root, "access_token") is not { Length: > 0 } accessToken)
        {
            return null;
        }

        return new TokenResponse
        {
            AccessToken = accessToken,
            TokenType = String(root, "token_type"),
            ExpiresIn = Seconds(root, "expires_in"),
            RefreshToken = String(root, "refresh_token"),
            Scope = String(root, "scope"),
            IdToken = String(root, "id_token"),
            RefreshTokenExpiresIn = Seconds(root, "refresh_token_expires_in"),
        };
    }

    private static ProviderError? ReadError(string body)
    {
        if (ParseObject(body) is not { } root || String(root, "error") is not { Length: > 0 } error)
        {
            return null;
        }

        var errorCodes = root.TryGetProperty("error_codes", out var codes) && codes.ValueKind == JsonValueKind.Array
            ? codes.EnumerateArray().Where(code => code.ValueKind == JsonValueKind.Number && code.TryGetInt64(out _)).Select(code => code.GetInt64()).ToList()
            : [];
        return new ProviderError(error, String(root, "error_description"), errorCodes);
    }

    private static JsonElement? ParseObject(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? String(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // Providers send a number of seconds, some as a string.
    private static TimeSpan? Seconds(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) && number >= 0)
        {
            return TimeSpan.FromSeconds(number);
        }

        return value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            ? TimeSpan.FromSeconds(parsed)
            : null;
    }
}

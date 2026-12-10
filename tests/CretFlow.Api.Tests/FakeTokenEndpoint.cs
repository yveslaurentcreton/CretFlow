using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace CretFlow.Api.Tests;

// A provider's authorization server in memory, behind the HTTP clients of the application: it issues codes bound to
// a code challenge, a redirect URI and a client, checks the verifier, the redirect URI and the secret on redemption,
// and keeps or rotates refresh tokens. Every value it issues is plainly synthetic. Answers can be scripted ahead
// (a 503 or an OAuth error), and a gate can hold every answer until a test releases it.
internal sealed class FakeTokenEndpoint
{
    private readonly ConcurrentDictionary<string, IssuedCode> _codes = new();
    private readonly ConcurrentDictionary<string, KnownRefreshToken> _refreshTokens = new();
    private readonly ConcurrentQueue<TokenRequest> _requests = new();
    private readonly ConcurrentQueue<string> _issuedValues = new();
    private readonly ConcurrentQueue<ScriptedAnswer> _script = new();
    private readonly ConcurrentDictionary<string, string?> _expectedSecrets = new();
    private int _counter;

    public string AccountKey { get; set; } = "synthetic-account-1";

    public string AccountName { get; set; } = "alex@example.com";

    public bool RotatesRefreshTokens { get; set; } = true;

    // Null grants what was asked for; a set grants exactly that.
    public IReadOnlyList<string>? GrantedScopes { get; set; }

    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromHours(1);

    // Builds the id_token for a client id and an account key, as a provider's endpoint would; null issues the test
    // profile's synthetic id token. Every id_token built this way counts as an issued value.
    public Func<string, string, string>? IdTokens { get; set; }

    // As Microsoft does when openid was asked for: a refresh answer with an id_token of the same account.
    public bool IssuesIdTokenOnRefresh { get; set; }

    // An answer without scope, which means "the scopes requested".
    public bool OmitsScope { get; set; }

    // As Google does for time-based access: refresh_token_expires_in in every answer; null sends none.
    public TimeSpan? RefreshTokenLifetime { get; set; }

    // While set, every answer waits for it.
    public TaskCompletionSource? Gate { get; set; }

    public IReadOnlyList<TokenRequest> Requests => [.. _requests];

    // Every code, refresh token and access token it issued, and every verifier and secret it received.
    public IReadOnlyList<string> IssuedAndReceivedValues => [.. _issuedValues];

    public int RequestCount => _requests.Count;

    public HttpMessageHandler CreateHandler() => new Handler(this);

    public void AnswerNext(HttpStatusCode statusCode, string? error = null) => _script.Enqueue(new ScriptedAnswer(statusCode, error, Body: null));

    // No answer at all, as when the connection to the provider fails.
    public void FailNextConnection() => _script.Enqueue(new ScriptedAnswer(HttpStatusCode.ServiceUnavailable, Error: null, Body: null, ConnectionFails: true));

    // An answer that no OAuth server gives, as a proxy or a filter on the way might: any body of any media type.
    public void AnswerNextWithBody(HttpStatusCode statusCode, string mediaType, string body) =>
        _script.Enqueue(new ScriptedAnswer(statusCode, Error: null, new StringContent(body, Encoding.UTF8, mediaType)));

    // As the provider does after the owner signed in: a code for the request in the authorization URL. The code is
    // for the given account, or for AccountKey at its redemption.
    public string SignIn(Uri authorizationUrl, string? accountKey = null)
    {
        var query = QueryHelpers.ParseQuery(authorizationUrl.Query);
        var code = Issue("synthetic-authorization-code");
        _codes[code] = new IssuedCode(query["client_id"]!, query["redirect_uri"]!, query["code_challenge"]!, query["scope"]!.ToString().Split(' '), accountKey);
        return code;
    }

    // As a provider does a minute or so after it issued a code: its redemption is answered invalid_grant.
    public void ExpireCode(string code) => _codes.TryRemove(code, out _);

    // A refresh token of a connection that the test stored itself.
    public void KnowRefreshToken(string refreshToken, string clientId, string? clientSecret, IReadOnlyList<string> scopes)
    {
        _refreshTokens[refreshToken] = new KnownRefreshToken(clientId, clientSecret, scopes, AccountKey);
        _issuedValues.Enqueue(refreshToken);
        if (clientSecret is not null)
        {
            _issuedValues.Enqueue(clientSecret);
        }
    }

    // The secret a client must send; null for a public client, which must send none.
    public void ExpectSecret(string clientId, string? clientSecret)
    {
        _expectedSecrets[clientId] = clientSecret;
        if (clientSecret is not null)
        {
            _issuedValues.Enqueue(clientSecret);
        }
    }

    private async Task<HttpResponseMessage> AnswerAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken))
            .ToDictionary(pair => pair.Key, pair => pair.Value.ToString(), StringComparer.Ordinal);
        _requests.Enqueue(new TokenRequest(request.Method, request.RequestUri!, form));
        foreach (var name in new[] { "code_verifier", "client_secret" })
        {
            if (form.TryGetValue(name, out var value))
            {
                _issuedValues.Enqueue(value);
            }
        }

        if (Gate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        if (_script.TryDequeue(out var scripted))
        {
            if (scripted.ConnectionFails)
            {
                throw new HttpRequestException("The synthetic connection to the token endpoint failed.");
            }

            return scripted.Error is null ? new HttpResponseMessage(scripted.StatusCode) { Content = scripted.Body } : Error(scripted.StatusCode, scripted.Error);
        }

        return form.GetValueOrDefault("grant_type") switch
        {
            "authorization_code" => Redeem(form),
            "refresh_token" => Refresh(form),
            _ => Error(HttpStatusCode.BadRequest, "unsupported_grant_type"),
        };
    }

    private HttpResponseMessage Redeem(Dictionary<string, string> form)
    {
        if (!_codes.TryRemove(form.GetValueOrDefault("code") ?? "", out var code)
            || form.GetValueOrDefault("redirect_uri") != code.RedirectUri
            || form.GetValueOrDefault("client_id") != code.ClientId
            || Challenge(form.GetValueOrDefault("code_verifier")) != code.CodeChallenge)
        {
            return Error(HttpStatusCode.BadRequest, "invalid_grant");
        }

        if (!SecretMatches(code.ClientId, form))
        {
            return Error(HttpStatusCode.Unauthorized, "invalid_client");
        }

        var refreshToken = Issue("synthetic-refresh-token");
        var scopes = GrantedScopes ?? code.Scopes;
        var accountKey = code.AccountKey ?? AccountKey;
        _refreshTokens[refreshToken] = new KnownRefreshToken(code.ClientId, _expectedSecrets.GetValueOrDefault(code.ClientId), scopes, accountKey);
        return Tokens(refreshToken, scopes, IdToken(code.ClientId, accountKey));
    }

    private HttpResponseMessage Refresh(Dictionary<string, string> form)
    {
        if (!_refreshTokens.TryGetValue(form.GetValueOrDefault("refresh_token") ?? "", out var known) || form.GetValueOrDefault("client_id") != known.ClientId)
        {
            return Error(HttpStatusCode.BadRequest, "invalid_grant");
        }

        if (form.GetValueOrDefault("client_secret") != known.ClientSecret)
        {
            return Error(HttpStatusCode.Unauthorized, "invalid_client");
        }

        // As Microsoft does: a new refresh token, while the one used stays valid.
        string? rotated = null;
        if (RotatesRefreshTokens)
        {
            rotated = Issue("synthetic-refresh-token");
            _refreshTokens[rotated] = known;
        }

        return Tokens(rotated, GrantedScopes ?? known.Scopes, IssuesIdTokenOnRefresh ? IdToken(known.ClientId, known.AccountKey) : null);
    }

    private string IdToken(string clientId, string accountKey)
    {
        if (IdTokens is null)
        {
            return $"{SyntheticAuthorizationProfile.IdTokenPrefix}|{accountKey}|{AccountName}";
        }

        var idToken = IdTokens(clientId, accountKey);
        _issuedValues.Enqueue(idToken);
        return idToken;
    }

    private bool SecretMatches(string clientId, Dictionary<string, string> form) =>
        form.GetValueOrDefault("client_secret") == _expectedSecrets.GetValueOrDefault(clientId);

    private HttpResponseMessage Tokens(string? refreshToken, IReadOnlyList<string> scopes, string? idToken)
    {
        var body = new Dictionary<string, object>
        {
            ["access_token"] = Issue("synthetic-access-token"),
            ["token_type"] = "Bearer",
            ["expires_in"] = (long)AccessTokenLifetime.TotalSeconds,
        };
        if (!OmitsScope)
        {
            body["scope"] = string.Join(' ', scopes);
        }

        if (refreshToken is not null)
        {
            body["refresh_token"] = refreshToken;
        }

        if (idToken is not null)
        {
            body["id_token"] = idToken;
        }

        if (RefreshTokenLifetime is { } refreshTokenLifetime)
        {
            body["refresh_token_expires_in"] = (long)refreshTokenLifetime.TotalSeconds;
        }

        return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
    }

    private static HttpResponseMessage Error(HttpStatusCode statusCode, string error) =>
        new(statusCode) { Content = JsonContent.Create(new { error, error_description = $"The synthetic token endpoint answers {error}." }) };

    private static string? Challenge(string? verifier) =>
        verifier is null ? null : Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private string Issue(string prefix)
    {
        var value = $"{prefix}-{Interlocked.Increment(ref _counter)}";
        _issuedValues.Enqueue(value);
        return value;
    }

    private sealed record IssuedCode(string ClientId, string RedirectUri, string CodeChallenge, IReadOnlyList<string> Scopes, string? AccountKey);

    private sealed record KnownRefreshToken(string ClientId, string? ClientSecret, IReadOnlyList<string> Scopes, string AccountKey);

    private sealed record ScriptedAnswer(HttpStatusCode StatusCode, string? Error, HttpContent? Body, bool ConnectionFails = false);

    // The HTTP client factory disposes its handlers; each one is a new wrapper around the same endpoint.
    private sealed class Handler(FakeTokenEndpoint endpoint) : HttpMessageHandler
    {
        private readonly FakeTokenEndpoint _endpoint = endpoint;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _endpoint.AnswerAsync(request, cancellationToken);
    }
}

internal sealed record TokenRequest(HttpMethod Method, Uri Address, IReadOnlyDictionary<string, string> Form)
{
    public string GrantType => Form["grant_type"];
}

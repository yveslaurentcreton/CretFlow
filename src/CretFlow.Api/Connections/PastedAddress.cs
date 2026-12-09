using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;

namespace CretFlow.Api.Connections;

// The address the owner pastes from the browser's address bar when the provider's redirect did not load (S-014). It
// comes from the clipboard, so it is read as hostile input: nothing here throws, and nothing of it is logged.
internal static class PastedAddress
{
    public const int MaximumLength = 4096;

    private const string Localhost = "localhost";

    private static readonly string[] AnswerParameters = ["code", "state", "error", "error_description"];

    // An absolute http or https URL, or null for anything else, a control character included.
    public static Uri? Parse(string address)
    {
        var trimmed = address.Trim();
        if (trimmed.Length is 0 or > MaximumLength || trimmed.Any(char.IsControl))
        {
            return null;
        }

        try
        {
            return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                ? uri
                : null;
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    // Scheme, host and path as in the redirect URI the authorization was started with, without user info, and on its
    // port unless the redirect goes to localhost, whose port Microsoft ignores and the owner's browser may show.
    public static bool IsAddressOf(Uri address, Uri redirectUri)
    {
        try
        {
            var isLocalhost = string.Equals(redirectUri.IdnHost, Localhost, StringComparison.OrdinalIgnoreCase);
            return address.Scheme == redirectUri.Scheme
                && address.UserInfo.Length == 0
                && string.Equals(address.IdnHost, redirectUri.IdnHost, StringComparison.OrdinalIgnoreCase)
                && (isLocalhost || address.Port == redirectUri.Port)
                && string.Equals(address.AbsolutePath, redirectUri.AbsolutePath, StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is UriFormatException or InvalidOperationException)
        {
            return false;
        }
    }

    // The provider's answer in the query, or null when it holds neither a code nor an error. A parameter of the answer
    // given twice is not taken, as at the redirect endpoint: the address is then not the one the provider sent.
    public static PastedAnswer? ReadAnswer(Uri address)
    {
        var query = QueryHelpers.ParseQuery(address.Query);
        if (AnswerParameters.Any(name => query.TryGetValue(name, out var values) && values.Count > 1))
        {
            return null;
        }

        var code = Single(query, "code");
        var error = Single(query, "error");
        if (code is null && error is null)
        {
            return null;
        }

        return new PastedAnswer(Single(query, "state"), code, error, Single(query, "error_description"));
    }

    private static string? Single(Dictionary<string, StringValues> query, string name) =>
        query.TryGetValue(name, out var values) && values.Count == 1 && !string.IsNullOrEmpty(values[0]) ? values[0] : null;
}

// Code is set unless Error is.
internal sealed record PastedAnswer(string? State, string? Code, string? Error, string? ErrorDescription)
{
    // The code and the state never reach a log, an exception or a debugger's view.
    public override string ToString() => nameof(PastedAnswer);
}

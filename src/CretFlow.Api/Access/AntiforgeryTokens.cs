using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.Options;

namespace CretFlow.Api.Access;

// The frontend reads the request token from a cookie and sends it back in a header with every state-changing
// request. The token belongs to the identity of the request, so it is issued again whenever the frontend asks
// for the session: at start, after sign-in and after sign-out.
internal sealed class AntiforgeryTokens(IAntiforgery antiforgery, IOptions<CretFlowOptions> options)
{
    public const string CookieName = "XSRF-TOKEN";
    public const string HeaderName = "X-XSRF-TOKEN";

    private readonly IAntiforgery _antiforgery = antiforgery;
    private readonly IOptions<CretFlowOptions> _options = options;

    public void Issue(HttpContext context)
    {
        var tokens = _antiforgery.GetAndStoreTokens(context);
        context.Response.Cookies.Append(CookieName, tokens.RequestToken!, new CookieOptions
        {
            HttpOnly = false,
            SameSite = SameSiteMode.Strict,
            Secure = _options.Value.IsHttps(),
            Path = "/",
        });
    }
}

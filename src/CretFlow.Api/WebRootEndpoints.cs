
namespace CretFlow.Api;

// The frontend's production build lies in wwwroot (`npm run build` in src/CretFlow.Web).
internal static class WebRootEndpoints
{
    private const string HashedAssetsPrefix = "assets/";

    public static IEndpointRouteBuilder MapWebRoot(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapStaticAssets().Add(CacheHashedAssetsForever);
        endpoints.MapFallback("/api/{**path}", () => TypedResults.NotFound());
        endpoints.MapFallbackToFile("index.html", new StaticFileOptions
        {
            OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache",
        });
        return endpoints;
    }

    // Vite names every file under assets/ after a hash of its content, which the SDK does not
    // recognise as a fingerprint; it would ask the browser to revalidate them on every load.
    private static void CacheHashedAssetsForever(EndpointBuilder endpoint)
    {
        if (endpoint is not RouteEndpointBuilder { RoutePattern.RawText: { } route } || !route.StartsWith(HashedAssetsPrefix, StringComparison.Ordinal))
        {
            return;
        }

        var serve = endpoint.RequestDelegate;
        if (serve is null)
        {
            return;
        }

        endpoint.RequestDelegate = context =>
        {
            context.Response.OnStarting(() =>
            {
                if (context.Response.StatusCode == StatusCodes.Status200OK)
                {
                    context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
                }

                return Task.CompletedTask;
            });
            return serve(context);
        };
    }
}

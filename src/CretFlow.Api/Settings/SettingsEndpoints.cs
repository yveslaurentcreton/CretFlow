using CretFlow.Api.Data;

namespace CretFlow.Api.Settings;

internal static class SettingsEndpoints
{
    public static IEndpointRouteBuilder MapSettingsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var settings = endpoints.MapGroup("/api/settings");
        settings.MapGet("/public-url", (GetPublicUrl getPublicUrl) => TypedResults.Ok(getPublicUrl.Execute().ToResponse()));
        settings.MapGet("/version", (GetVersion getVersion) => TypedResults.Ok(new GetVersionResponse(getVersion.Execute())));
        settings.MapPost("/backups", (BackUpNow backUpNow) => TypedResults.Ok(backUpNow.Execute().ToResponse()));
        return endpoints;
    }

    private static GetPublicUrlResponse ToResponse(this PublicUrl publicUrl)
    {
        return new GetPublicUrlResponse(
            PublicUrl: publicUrl.Url.AbsoluteUri,
            RedirectUri: publicUrl.RedirectUri.AbsoluteUri);
    }

    private static BackUpNowResponse ToResponse(this DatabaseBackupFile backup)
    {
        return new BackUpNowResponse(
            FileName: backup.FileName,
            CreatedAt: backup.CreatedAtUtc);
    }
}

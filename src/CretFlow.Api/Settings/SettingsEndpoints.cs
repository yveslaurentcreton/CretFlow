using CretFlow.Api.Data;

namespace CretFlow.Api.Settings;

internal static class SettingsEndpoints
{
    public static IEndpointRouteBuilder MapSettingsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var settings = endpoints.MapGroup("/api/settings");
        settings.MapPost("/backups", (BackUpNow backUpNow) => TypedResults.Ok(backUpNow.Execute().ToResponse()));
        return endpoints;
    }

    private static BackUpNowResponse ToResponse(this DatabaseBackupFile backup)
    {
        return new BackUpNowResponse(
            FileName: backup.FileName,
            CreatedAt: backup.CreatedAtUtc);
    }
}

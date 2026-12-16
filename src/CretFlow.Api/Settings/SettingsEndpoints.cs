using CretFlow.Api.Data;
using CretFlow.Api.Flows;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CretFlow.Api.Settings;

internal static class SettingsEndpoints
{
    public static IEndpointRouteBuilder MapSettingsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var settings = endpoints.MapGroup("/api/settings");
        // As under /api/flows: a request body larger than the limit is answered 413 before its endpoint runs
        // (RequestBodyLimit). No endpoint of this group reads more, and "Back up now" reads none at all.
        settings.WithMetadata(new RequestSizeLimit(FlowRoutes.MaximumRequestBodySize));
        settings.MapGet("/public-url", (GetPublicUrl getPublicUrl) => TypedResults.Ok(getPublicUrl.Execute().ToResponse()));
        settings.MapGet("/version", (GetVersion getVersion) => TypedResults.Ok(new GetVersionResponse(getVersion.Execute())));
        settings.MapPost("/backups", WriteBackup);
        return endpoints;
    }

    // The reason of a backup that fails is in the log, not in the answer: it may name paths of the machine.
    private static Results<Ok<BackUpNowResponse>, ProblemHttpResult> WriteBackup(BackUpNow backUpNow) =>
        backUpNow.Execute() is { } backup
            ? TypedResults.Ok(backup.ToResponse())
            : TypedResults.Problem(title: "The backup could not be written.", statusCode: StatusCodes.Status500InternalServerError);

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

using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using OneLoaf.CoreApi.Application.Recipes;
using OneLoaf.ServiceDefaults.Constants;

namespace OneLoaf.CoreApi.Endpoints;

/// <summary>Photos and videos of the stages of own recipes; a batch shows them next to the stage instructions.</summary>
public static class StageMediaEndpoints
{
    // Multipart boundaries, headers and the caption around the file.
    private const long UploadOverheadBytes = 64 * 1024;

    /// <summary>Route of the media of a recipe stage.</summary>
    public const string StageRoute = Routes.ApiV1 + "/recipe-stages/{stageId:guid}/media";

    /// <summary>Route of a media item.</summary>
    public const string MediaRoute = Routes.ApiV1 + "/stage-media/{id:guid}";

    /// <summary>Maps the endpoints.</summary>
    public static IEndpointRouteBuilder MapStageMediaEndpoints(this IEndpointRouteBuilder app)
    {
        var stage = app.MapGroup(StageRoute).WithTags(ApiTags.Recipes).RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status404NotFound);
        stage.MapGet("/", async (Guid stageId, StageMediaService s, CancellationToken ct) => TypedResults.Ok(await s.ListAsync(stageId, ct)))
            .WithName("ListStageMedia").WithSummary("Photos and videos of a recipe stage").WithDescription("Oldest first.");
        stage.MapPost("/", UploadAsync)
            .DisableAntiforgery()
            .Accepts<IFormFile>("multipart/form-data")
            .WithMetadata(new RequestSizeLimitAttribute(StageMediaLimits.MaxVideoBytes + UploadOverheadBytes))
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithName("UploadStageMedia").WithSummary("Upload a photo or a video of a recipe stage")
            .WithDescription("multipart/form-data with the file in the field 'file' and an optional 'caption' (up to 200 characters). " +
                             "JPEG, PNG or WebP up to 5 MB, MP4 or WebM up to 50 MB (checked by content); at most 6 files per stage. " +
                             "A variant shares the media of the stages it inherits.");

        var media = app.MapGroup(MediaRoute).WithTags(ApiTags.Recipes).ProducesProblem(StatusCodes.Status404NotFound);
        media.MapGet("/", DownloadAsync).RequireAuthorization()
            .Produces<Stream>(StatusCodes.Status200OK, "image/jpeg", "image/png", "image/webp", "video/mp4", "video/webm")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("GetStageMedia").WithSummary("The file of a photo or a video").WithDescription("Only the owner of the recipe.");
        media.MapPost("/link", async (Guid id, StageMediaService s, CancellationToken ct) => TypedResults.Ok(await s.CreateLinkAsync(id, ct)))
            .RequireAuthorization().ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("CreateStageMediaLink").WithSummary("A link for a player")
            .WithDescription("A video element cannot send the bearer token: it plays the file through this link, which works " +
                             "for 30 minutes. The URL is absolute (the storage) or relative to the API (see GetStageMediaStream).");
        media.MapGet("/stream", StreamAsync).AllowAnonymous()
            .Produces<Stream>(StatusCodes.Status200OK, "video/mp4", "video/webm", "image/jpeg", "image/png", "image/webp")
            .WithName("GetStageMediaStream").WithSummary("The file behind a link for a player")
            .WithDescription("No bearer token: the link is signed and expires. Supports Range requests, so a player can seek. " +
                             "404 for a wrong or expired signature.");
        media.MapDelete("/", async (Guid id, StageMediaService s, CancellationToken ct) =>
            {
                await s.DeleteAsync(id, ct);
                return TypedResults.NoContent();
            })
            .RequireAuthorization().ProducesProblem(StatusCodes.Status401Unauthorized)
            .WithName("DeleteStageMedia").WithSummary("Delete a photo or a video of a recipe stage")
            .WithDescription("Only the owner of the recipe. The file is deleted with the row.");
        return app;
    }

    private static async Task<Created<StageMediaDto>> UploadAsync(
        Guid stageId, IFormFile file, [FromForm] string? caption, StageMediaService media, CancellationToken ct)
    {
        await using var content = file.OpenReadStream();
        var created = await media.UploadAsync(stageId, content, file.Length, caption, ct);
        return TypedResults.Created(created.Url, created);
    }

    private static async Task<FileStreamHttpResult> DownloadAsync(Guid id, StageMediaService media, CancellationToken ct)
    {
        var file = await media.OpenAsync(id, ct);
        return TypedResults.Stream(file.Content, file.ContentType, enableRangeProcessing: true);
    }

    private static async Task<FileStreamHttpResult> StreamAsync(
        Guid id, long? expires, string? signature, StageMediaService media, CancellationToken ct)
    {
        var file = await media.OpenByLinkAsync(id, expires ?? 0, signature, ct);
        return TypedResults.Stream(file.Content, file.ContentType, enableRangeProcessing: true);
    }
}

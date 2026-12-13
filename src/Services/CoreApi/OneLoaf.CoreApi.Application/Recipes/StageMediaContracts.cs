using OneLoaf.CoreApi.Application.History;

namespace OneLoaf.CoreApi.Application.Recipes;

/// <summary>A photo or a video that shows how to do a recipe stage.</summary>
/// <param name="Id">Media item.</param>
/// <param name="Kind"><c>photo</c> or <c>video</c>.</param>
/// <param name="ContentType">image/jpeg, image/png, image/webp, video/mp4 or video/webm.</param>
/// <param name="Caption">What it shows; null without a caption.</param>
/// <param name="Url">Relative URL of the file (needs the bearer token). A video is played through a link, see <see cref="StageMediaLinkDto"/>.</param>
/// <param name="CreatedAt">Upload time.</param>
public sealed record StageMediaDto(Guid Id, string Kind, string ContentType, string? Caption, string Url, DateTimeOffset CreatedAt)
{
    /// <summary>Kind of a photo.</summary>
    public const string Photo = "photo";

    /// <summary>Kind of a video.</summary>
    public const string Video = "video";

    /// <summary>Relative URL of the file of a media item.</summary>
    public static string UrlOf(Guid mediaId) => $"/api/v1/stage-media/{mediaId}";

    /// <summary>The media item of a stored row.</summary>
    public static StageMediaDto From(Guid id, string contentType, string? caption, DateTimeOffset createdAt) =>
        new(id, contentType.StartsWith("video/", StringComparison.Ordinal) ? Video : Photo, contentType, caption, UrlOf(id), createdAt);
}

/// <summary>A link a player can open without the bearer token; valid for a short time.</summary>
/// <param name="Url">Absolute URL of the storage, or a URL relative to the API.</param>
/// <param name="ExpiresAt">When the link stops working.</param>
public sealed record StageMediaLinkDto(string Url, DateTimeOffset ExpiresAt);

/// <summary>A stored media row.</summary>
/// <param name="Id">Media item.</param>
/// <param name="StorageKey">Key of the file in the storage.</param>
/// <param name="ContentType">Media type.</param>
/// <param name="Caption">Caption.</param>
/// <param name="CreatedAt">Upload time.</param>
public sealed record StageMediaRow(Guid Id, string StorageKey, string ContentType, string? Caption, DateTimeOffset CreatedAt);

/// <summary>The <c>recipe_stage_media</c> table; scoped to the owner of the recipe.</summary>
public interface IStageMediaRepository
{
    /// <summary>Media count of a stage of an own recipe, or null when the stage is not the owner's.</summary>
    Task<int?> CountAsync(Guid ownerId, Guid recipeStageId, CancellationToken cancellationToken);

    /// <summary>Media of a stage of an own recipe, oldest first.</summary>
    Task<IReadOnlyList<StageMediaRow>> ListAsync(Guid ownerId, Guid recipeStageId, CancellationToken cancellationToken);

    /// <summary>A media item of an own recipe, or null.</summary>
    Task<StageMediaRow?> GetAsync(Guid ownerId, Guid mediaId, CancellationToken cancellationToken);

    /// <summary>A media item by id alone, for a signed link; or null.</summary>
    Task<StageMediaRow?> FindAsync(Guid mediaId, CancellationToken cancellationToken);

    /// <summary>Stores the row.</summary>
    Task<StageMediaRow> AddAsync(Guid recipeStageId, Guid mediaId, string storageKey, string contentType, string? caption, CancellationToken cancellationToken);

    /// <summary>Deletes the row.</summary>
    Task DeleteAsync(Guid mediaId, CancellationToken cancellationToken);

    /// <summary>
    /// Storage keys of the media of an own recipe; with <paramref name="keptStageIds"/> only of the stages that are not
    /// among them, which is what a save of the recipe is about to remove.
    /// </summary>
    Task<IReadOnlyList<string>> StorageKeysAsync(Guid ownerId, Guid recipeId, IReadOnlyCollection<Guid>? keptStageIds, CancellationToken cancellationToken);
}

/// <summary>Limits of stage media.</summary>
public static class StageMediaLimits
{
    /// <summary>Largest video file.</summary>
    public const long MaxVideoBytes = 50L * 1024 * 1024;

    /// <summary>Most photos and videos per stage.</summary>
    public const int MaxPerStage = 6;

    /// <summary>Longest caption.</summary>
    public const int MaxCaptionLength = 200;

    /// <summary>How long a link for a player works.</summary>
    public static readonly TimeSpan LinkLifetime = TimeSpan.FromMinutes(30);
}

/// <summary>Formats accepted for stage media, recognised by the file signature (not by the declared type).</summary>
public static class StageMediaFormats
{
    /// <summary>Media type and file extension, or null for anything else.</summary>
    public static (string ContentType, string Extension)? Detect(ReadOnlySpan<byte> header)
    {
        if (PhotoFormats.Detect(header) is { } photo)
        {
            return photo;
        }

        if (header.Length >= 12 && header[4..8].SequenceEqual("ftyp"u8) && IsMp4Brand(header[8..12]))
        {
            return ("video/mp4", "mp4");
        }

        if (header.Length >= 4 && header[..4].SequenceEqual(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }))
        {
            return ("video/webm", "webm");
        }

        return null;
    }

    /// <summary>
    /// The container is shared with HEIC and AVIF images, audio and QuickTime: only the brands of MP4 video pass.
    /// </summary>
    private static bool IsMp4Brand(ReadOnlySpan<byte> brand) =>
        brand[..3].SequenceEqual("iso"u8) || brand[..3].SequenceEqual("mp4"u8) || brand.SequenceEqual("avc1"u8)
        || brand.SequenceEqual("M4V "u8) || brand.SequenceEqual("mmp4"u8) || brand.SequenceEqual("dash"u8);
}

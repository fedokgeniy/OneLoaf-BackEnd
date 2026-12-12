using System.Globalization;
using OneLoaf.CoreApi.Application.History;
using OneLoaf.SharedKernel.Exceptions;
using OneLoaf.SharedKernel.Security;

namespace OneLoaf.CoreApi.Application.Recipes;

/// <summary>
/// Photos and videos of the stages of own recipes. The files are kept in the photo storage under the owner's prefix;
/// a batch shows the media of the recipe stage it was planned from.
/// </summary>
public sealed class StageMediaService(
    IStageMediaRepository media, IPhotoStorage storage, MediaLinkSigner signer, TimeProvider timeProvider, ICurrentUser currentUser)
{
    private const string StageNotFoundMessage = "The recipe stage was not found.";
    private const string MediaNotFoundMessage = "The photo or video was not found.";

    /// <summary>Stores an uploaded photo or video; 422 for another format, an empty or too large file, or too many files.</summary>
    public async Task<StageMediaDto> UploadAsync(Guid recipeStageId, Stream content, long length, string? caption, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var count = await media.CountAsync(currentUser.Id, recipeStageId, cancellationToken) ?? throw new NotFoundException(StageNotFoundMessage);
        if (count >= StageMediaLimits.MaxPerStage)
        {
            throw new BusinessRuleException($"A stage can have at most {StageMediaLimits.MaxPerStage} photos and videos.");
        }

        var text = string.IsNullOrWhiteSpace(caption) ? null : caption.Trim();
        if (text is { Length: > StageMediaLimits.MaxCaptionLength })
        {
            throw new BusinessRuleException($"The caption can be at most {StageMediaLimits.MaxCaptionLength} characters long.");
        }

        var header = new byte[PhotoFormats.SignatureLength];
        var read = await content.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken);
        var format = StageMediaFormats.Detect(header.AsSpan(0, read))
                     ?? throw new BusinessRuleException("Only JPEG, PNG and WebP images and MP4 and WebM videos are accepted.");
        var isVideo = format.ContentType.StartsWith("video/", StringComparison.Ordinal);
        var limit = isVideo ? StageMediaLimits.MaxVideoBytes : PhotoLimits.MaxBytes;
        if (length <= 0 || length > limit)
        {
            throw new BusinessRuleException($"The {(isVideo ? "video" : "photo")} must be between 1 byte and {limit / 1024 / 1024} MB.");
        }

        var mediaId = Guid.NewGuid();
        var key = $"{currentUser.Id:N}/stages/{recipeStageId:N}/{mediaId:N}.{format.Extension}";
        content.Position = 0;
        await storage.SaveAsync(key, content, cancellationToken);
        try
        {
            return ToDto(await media.AddAsync(recipeStageId, mediaId, key, format.ContentType, text, cancellationToken));
        }
        catch
        {
            await storage.DeleteAsync(key, CancellationToken.None);
            throw;
        }
    }

    /// <summary>Media of a stage of an own recipe.</summary>
    public async Task<IReadOnlyList<StageMediaDto>> ListAsync(Guid recipeStageId, CancellationToken cancellationToken)
    {
        _ = await media.CountAsync(currentUser.Id, recipeStageId, cancellationToken) ?? throw new NotFoundException(StageNotFoundMessage);
        return (await media.ListAsync(currentUser.Id, recipeStageId, cancellationToken)).Select(ToDto).ToList();
    }

    /// <summary>The file of an own media item.</summary>
    public async Task<PhotoContent> OpenAsync(Guid mediaId, CancellationToken cancellationToken)
    {
        var row = await media.GetAsync(currentUser.Id, mediaId, cancellationToken) ?? throw new NotFoundException(MediaNotFoundMessage);
        return await OpenAsync(row, cancellationToken);
    }

    /// <summary>
    /// A link a player can open without the bearer token: a temporary URL of the storage when it can issue one,
    /// otherwise a signed URL of this API.
    /// </summary>
    public async Task<StageMediaLinkDto> CreateLinkAsync(Guid mediaId, CancellationToken cancellationToken)
    {
        var row = await media.GetAsync(currentUser.Id, mediaId, cancellationToken) ?? throw new NotFoundException(MediaNotFoundMessage);
        var expiresAt = timeProvider.GetUtcNow().Add(StageMediaLimits.LinkLifetime);
        if (await storage.GetTemporaryUrlAsync(row.StorageKey, StageMediaLimits.LinkLifetime, cancellationToken) is { } direct)
        {
            return new StageMediaLinkDto(direct.ToString(), expiresAt);
        }

        var expires = expiresAt.ToUnixTimeSeconds();
        var url = string.Create(CultureInfo.InvariantCulture,
            $"{StageMediaDto.UrlOf(mediaId)}/stream?expires={expires}&signature={signer.Sign(mediaId, expires)}");
        return new StageMediaLinkDto(url, expiresAt);
    }

    /// <summary>The file behind a signed link; 404 for a wrong or expired signature.</summary>
    public async Task<PhotoContent> OpenByLinkAsync(Guid mediaId, long expires, string? signature, CancellationToken cancellationToken)
    {
        if (!signer.IsValid(mediaId, expires, signature, timeProvider.GetUtcNow()))
        {
            throw new NotFoundException(MediaNotFoundMessage);
        }

        var row = await media.FindAsync(mediaId, cancellationToken) ?? throw new NotFoundException(MediaNotFoundMessage);
        return await OpenAsync(row, cancellationToken);
    }

    /// <summary>Deletes an own media item and its file.</summary>
    public async Task DeleteAsync(Guid mediaId, CancellationToken cancellationToken)
    {
        var row = await media.GetAsync(currentUser.Id, mediaId, cancellationToken) ?? throw new NotFoundException(MediaNotFoundMessage);
        await media.DeleteAsync(mediaId, cancellationToken);
        await storage.DeleteAsync(row.StorageKey, cancellationToken);
    }

    private async Task<PhotoContent> OpenAsync(StageMediaRow row, CancellationToken cancellationToken)
    {
        var stream = await storage.OpenReadAsync(row.StorageKey, cancellationToken) ?? throw new NotFoundException(MediaNotFoundMessage);
        return new PhotoContent(stream, row.ContentType);
    }

    private static StageMediaDto ToDto(StageMediaRow row) => StageMediaDto.From(row.Id, row.ContentType, row.Caption, row.CreatedAt);
}

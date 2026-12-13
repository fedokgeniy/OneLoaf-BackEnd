using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.Shared.Ui;

namespace OneLoaf.Web.Shared.Api;

/// <summary>Photos and videos of recipe stages (Core API); used by the recipe editor and the batch screen.</summary>
public interface IStageMediaApi
{
    /// <summary><c>POST recipe-stages/{stageId}/media</c>: 422 for another format, a file that is too large or too many files.</summary>
    Task<ApiResult<StageMediaDto>> UploadAsync(Guid stageId, PhotoFile file, string? caption, CancellationToken ct = default);

    /// <summary><c>GET stage-media/{id}</c>: the file with the bearer token.</summary>
    Task<ApiResult<FileDownload>> DownloadAsync(Guid mediaId, CancellationToken ct = default);

    /// <summary><c>POST stage-media/{id}/link</c>: a link for a player, with an absolute URL.</summary>
    Task<ApiResult<StageMediaLinkDto>> CreateLinkAsync(Guid mediaId, CancellationToken ct = default);

    /// <summary><c>DELETE stage-media/{id}</c>.</summary>
    Task<ApiResult> DeleteAsync(Guid mediaId, CancellationToken ct = default);
}

/// <inheritdoc />
public sealed class StageMediaApi(ApiClientFactory api) : IStageMediaApi
{
    /// <inheritdoc />
    public async Task<ApiResult<StageMediaDto>> UploadAsync(Guid stageId, PhotoFile file, string? caption, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        using var stream = new MemoryStream(file.Content);
        return await api.Core.PostFileAsync<StageMediaDto>($"api/v1/recipe-stages/{stageId}/media", stream, file.FileName, file.ContentType,
            string.IsNullOrWhiteSpace(caption) ? null : new Dictionary<string, string> { ["caption"] = caption.Trim() }, ct);
    }

    /// <inheritdoc />
    public Task<ApiResult<FileDownload>> DownloadAsync(Guid mediaId, CancellationToken ct = default) =>
        api.Core.DownloadAsync($"api/v1/stage-media/{mediaId}", ct);

    /// <inheritdoc />
    public async Task<ApiResult<StageMediaLinkDto>> CreateLinkAsync(Guid mediaId, CancellationToken ct = default)
    {
        var core = api.Core;
        return await core.PostEmptyAsync<StageMediaLinkDto>($"api/v1/stage-media/{mediaId}/link", ct) switch
        {
            ApiResult<StageMediaLinkDto>.Success { Value: var link } when !link.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase) =>
                ApiResult<StageMediaLinkDto>.Ok(link with { Url = core.Resolve(link.Url).ToString() }),
            var result => result,
        };
    }

    /// <inheritdoc />
    public Task<ApiResult> DeleteAsync(Guid mediaId, CancellationToken ct = default) =>
        api.Core.DeleteAsync($"api/v1/stage-media/{mediaId}", ct);
}

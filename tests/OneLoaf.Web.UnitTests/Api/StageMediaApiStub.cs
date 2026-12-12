using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.Shared.Ui;

namespace OneLoaf.Web.UnitTests.Api;

/// <summary>Fake stage media API: every file is a small PNG and every link a fixed address.</summary>
internal sealed class StageMediaApiStub : IStageMediaApi
{
    public const string LinkUrl = "https://core.test/api/v1/stage-media/stream?signature=test";

    public Task<ApiResult<StageMediaDto>> UploadAsync(Guid stageId, PhotoFile file, string? caption, CancellationToken ct = default) =>
        Task.FromResult(ApiResult<StageMediaDto>.Ok(new StageMediaDto(Guid.NewGuid(), "photo", file.ContentType, caption, "/media", DateTimeOffset.UnixEpoch)));

    public Task<ApiResult<FileDownload>> DownloadAsync(Guid mediaId, CancellationToken ct = default) =>
        Task.FromResult(ApiResult<FileDownload>.Ok(new FileDownload([1, 2, 3], "image/png", null)));

    public Task<ApiResult<StageMediaLinkDto>> CreateLinkAsync(Guid mediaId, CancellationToken ct = default) =>
        Task.FromResult(ApiResult<StageMediaLinkDto>.Ok(new StageMediaLinkDto(LinkUrl, DateTimeOffset.UnixEpoch.AddMinutes(30))));

    public Task<ApiResult> DeleteAsync(Guid mediaId, CancellationToken ct = default) => Task.FromResult(ApiResult.Ok);
}

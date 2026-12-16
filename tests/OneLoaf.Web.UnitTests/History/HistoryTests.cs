using Fluxor;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using OneLoaf.Web.Features.History;
using OneLoaf.Web.Features.History.Pages;
using OneLoaf.Web.Features.History.Services;
using OneLoaf.Web.Features.History.State;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Auth;
using OneLoaf.Web.Shared.Contracts;
using OneLoaf.Web.Shared.Contracts.Assistant;
using OneLoaf.Web.Shared.Contracts.Core;

namespace OneLoaf.Web.UnitTests.History;

public sealed class HistoryTests : BunitContext
{
    private static readonly Guid RecordId = Guid.NewGuid();
    private static readonly Guid RecipeId = Guid.NewGuid();
    private readonly Api _api = new();

    public HistoryTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(TimeProvider.System);
        Services.AddScoped<OneLoaf.Web.Shared.Device.DeviceContext>();
        Services.AddSingleton<IHistoryApi>(_api);
        Services.AddSingleton<OneLoaf.Web.Shared.Api.IStageMediaApi>(new OneLoaf.Web.UnitTests.Api.StageMediaApiStub());
        Services.AddFluxor(o => o.ScanAssemblies(typeof(SessionState).Assembly, typeof(HistoryFeature).Assembly));
        Render<Fluxor.Blazor.Web.StoreInitializer>();
    }

    [Fact]
    public void HistoryPage_RatingChip_ReloadsWithMinimumRating()
    {
        var cut = Render<HistoryPage>();
        cut.WaitForAssertion(() => Assert.Contains("White loaf", cut.Find(".hist-bake").TextContent));
        Assert.Equal("Rated 4 of 5", cut.Find(".hist-stars").GetAttribute("aria-label"));

        cut.Find(".history__chip").Click();

        cut.WaitForAssertion(() => Assert.Equal(4, _api.LastQuery?.MinRating));
        Assert.Equal("true", cut.Find(".history__chip").GetAttribute("aria-pressed"));
    }

    [Fact]
    public void DeleteBake_AfterConfirmation_DeletesTheRecordAndLeavesForTheHistory()
    {
        var actions = Render<Microsoft.AspNetCore.Components.Sections.SectionOutlet>(p => p.Add(x => x.SectionName, OneLoaf.Web.Shared.Ui.PageTitleSection.Actions));
        var cut = Render<BakeRecordPage>(p => p.Add(x => x.Id, RecordId));
        cut.WaitForAssertion(() => cut.Find("textarea"));

        actions.WaitForElement("button[aria-expanded]").Click();
        actions.Find("[role=menuitem]").Click();
        Assert.Null(_api.Deleted);
        cut.FindAll("dialog button").Single(b => b.TextContent.Contains("Delete bake", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => Assert.Equal(RecordId, _api.Deleted));
        cut.WaitForAssertion(() => Assert.EndsWith("/history", Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal));
    }

    [Fact]
    public void SaveFeedback_RatingAndComment_SendsThePatch()
    {
        var cut = Render<BakeRecordPage>(p => p.Add(x => x.Id, RecordId));
        cut.WaitForAssertion(() => cut.Find("textarea"));

        cut.FindAll(".ol-rating input")[3].Change("4");
        cut.Find("textarea").Change("  Good oven spring  ");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.NotNull(_api.Rated));
        Assert.Equal(4, _api.Rated!.Rating);
        Assert.Equal("Good oven spring", _api.Rated.Comment);
    }

    [Fact]
    public void Analyse_WithoutFeedback_AsksForFeedbackAndFocusesTheComment()
    {
        _api.AnalysisResult = new ApiResult<AnalysisDto>.Failure(ApiError.FromStatus(422) with { Detail = "Add a rating or a comment before asking for an analysis." });
        var cut = Render<BakeRecordPage>(p => p.Add(x => x.Id, RecordId));
        cut.WaitForAssertion(() => cut.Find("textarea"));

        cut.FindAll("button").Single(b => b.TextContent.Contains("Ask the assistant", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => Assert.Contains("before asking for an analysis", cut.Markup, StringComparison.Ordinal));
        cut.WaitForAssertion(() => Assert.Contains(JSInterop.Invocations, i => i.Identifier.Contains("focus", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void Analyse_Success_ShowsAnalysisAndUnverifiedNumbers()
    {
        _api.AnalysisResult = new ApiResult<AnalysisDto>.Success(new AnalysisDto(RecordId, "Bulk ran long.", ["27 °C"]));
        var cut = Render<BakeRecordPage>(p => p.Add(x => x.Id, RecordId));
        cut.WaitForAssertion(() => cut.Find("textarea"));

        cut.FindAll("button").Single(b => b.TextContent.Contains("Ask the assistant", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => Assert.Contains("Bulk ran long.", cut.Find(".bake__analysis-text").TextContent));
        Assert.Contains("27 °C", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("Ask the assistant again", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void UploadPhoto_Success_EndsUploadingAndShowsThePhoto()
    {
        var cut = Render<BakeRecordPage>(p => p.Add(x => x.Id, RecordId));
        cut.WaitForAssertion(() => cut.Find("textarea"));

        Services.GetRequiredService<IDispatcher>().Dispatch(new UploadPhoto(RecordId, [1, 2, 3], "crumb.png", "image/png"));

        cut.WaitForAssertion(() => Assert.StartsWith("data:image/png", cut.Find(".crumb img").GetAttribute("src"), StringComparison.Ordinal));
        Assert.Empty(cut.FindAll(".crumb--busy"));
        Assert.False(Services.GetRequiredService<IState<BakeRecordState>>().Value.Uploading);
    }

    private sealed class Api : IHistoryApi
    {
        private static readonly BakeRecordDto Record = new(RecordId, null, new DateOnly(2026, 11, 21), 3, 6.05m, "EUR", null, null, null, null,
            [new BakeRecordItemDto(Guid.NewGuid(), RecipeId, "White loaf", 3, 6.05m)], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, []);

        private IReadOnlyList<BakeRecordPhotoDto> _photos = [];

        public HistoryQuery? LastQuery { get; private set; }

        public UpdateBakeRecordRequest? Rated { get; private set; }

        public ApiResult<AnalysisDto> AnalysisResult { get; set; } = new ApiResult<AnalysisDto>.Failure(ApiError.FromStatus(503));

        public Task<ApiResult<PagedResult<BakeRecordSummaryDto>>> ListAsync(HistoryQuery query, int page, CancellationToken ct = default)
        {
            LastQuery = query;
            return Ok(new PagedResult<BakeRecordSummaryDto>(
                [new BakeRecordSummaryDto(RecordId, null, new DateOnly(2026, 11, 21), 3, 6.05m, "EUR", 4, false, ["White loaf"], 0)], 1, 20, 1));
        }

        public Task<ApiResult<IReadOnlyList<BakeStatisticsDto>>> GetStatisticsAsync(CancellationToken ct = default) =>
            Ok<IReadOnlyList<BakeStatisticsDto>>([new BakeStatisticsDto(RecipeId, "White loaf", 1, 3, 4m, 1, 2.02m, new DateOnly(2026, 11, 21), new DateOnly(2026, 11, 21))]);

        public Task<ApiResult<BakeRecordDto>> GetAsync(Guid id, CancellationToken ct = default) => Ok(Record with { Photos = _photos });

        public Task<ApiResult<BakeRecordDto>> RateAsync(Guid id, UpdateBakeRecordRequest request, CancellationToken ct = default)
        {
            Rated = request;
            return Ok(Record with { Rating = request.Rating, Comment = request.Comment });
        }

        public Task<ApiResult<IReadOnlyList<StageLogEntryDto>>> GetStageLogAsync(Guid id, CancellationToken ct = default) => Ok<IReadOnlyList<StageLogEntryDto>>([]);

        public Task<ApiResult<FileDownload>> GetPhotoAsync(Guid id, Guid photoId, CancellationToken ct = default) => Ok(new FileDownload([1, 2, 3], "image/png", null));

        public Task<ApiResult<BakeRecordPhotoDto>> UploadPhotoAsync(Guid id, Stream file, string fileName, string contentType, CancellationToken ct = default)
        {
            var photo = new BakeRecordPhotoDto(Guid.NewGuid(), contentType, string.Empty, DateTimeOffset.UnixEpoch);
            _photos = [photo];
            return Ok(photo);
        }

        public Guid? Deleted { get; private set; }

        public Task<ApiResult> DeleteAsync(Guid id, CancellationToken ct = default)
        {
            Deleted = id;
            return Task.FromResult(ApiResult.Ok);
        }

        public Task<ApiResult> DeletePhotoAsync(Guid id, Guid photoId, CancellationToken ct = default) => Task.FromResult(ApiResult.Ok);

        public Task<ApiResult<AnalysisDto>> AnalyseAsync(Guid id, CancellationToken ct = default) => Task.FromResult(AnalysisResult);

        private static Task<ApiResult<T>> Ok<T>(T value) => Task.FromResult<ApiResult<T>>(new ApiResult<T>.Success(value));
    }
}

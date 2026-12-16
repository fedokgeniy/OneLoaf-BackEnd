using Microsoft.Extensions.Time.Testing;
using OneLoaf.Web.Features.Production.Pages;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.UnitTests.Api;

namespace OneLoaf.Web.UnitTests.Production;

public sealed class BatchPageTests : BunitContext
{
    private static readonly Guid BatchId = Guid.NewGuid();
    private readonly Api _api = new();

    private readonly FakeTimeProvider _time = new(DateTimeOffset.UnixEpoch.AddMinutes(5));

    public BatchPageTests() => this.AddProductionFakes(_api, _time);

    [Fact]
    public void Start_CurrentStage_CallsTheApiAndCountsDownToTheEndOfTheStage()
    {
        var cut = Render<BatchPage>(p => p.Add(page => page.Id, BatchId));
        cut.WaitForAssertion(() => Assert.Contains("0 of 2 stages done", cut.Find(".batch__facts").TextContent));
        Assert.Empty(cut.FindAll(".comments"));

        cut.Find(".now-card__actions .ol-btn--primary").Click();

        cut.WaitForAssertion(() => cut.Find(".now-card--running"));
        Assert.Equal(("start", _api.Stages[0].Id), _api.LastAction);

        Assert.Equal("15:00", cut.Find("[role=timer]").TextContent);
        _time.Advance(TimeSpan.FromSeconds(1));
        cut.WaitForAssertion(() => Assert.Equal("14:59", cut.Find("[role=timer]").TextContent));
        Assert.Equal("Ready", cut.Find(".now-card__actions .ol-btn--primary").TextContent.Trim());
    }

    [Fact]
    public void TimeOfTheStageIsOver_AsksTheApiAgainAndShowsTheBatchItCompleted()
    {
        var cut = Render<BatchPage>(p => p.Add(page => page.Id, BatchId));
        cut.WaitForElement(".now-card__actions .ol-btn--primary").Click();
        cut.WaitForAssertion(() => cut.Find("[role=timer]"));
        _api.FinishByTheClock();

        _time.Advance(TimeSpan.FromMinutes(20));

        cut.WaitForAssertion(() => Assert.Contains("Batch completed", cut.Find(".batch__now").TextContent));
        Assert.Empty(cut.FindAll("[role=timer]"));
    }

    [Fact]
    public void Pause_RunningBatch_StopsTheCountdownAndKeepsAComment()
    {
        var cut = Render<BatchPage>(p => p.Add(page => page.Id, BatchId));
        cut.WaitForElement(".now-card__actions .ol-btn--primary").Click();
        cut.WaitForAssertion(() => cut.Find("[role=timer]"));
        var actions = Render<Microsoft.AspNetCore.Components.Sections.SectionOutlet>(p => p.Add(x => x.SectionName, OneLoaf.Web.Shared.Ui.PageTitleSection.Actions));

        actions.WaitForElement(".ol-btn--secondary").Click();

        cut.WaitForAssertion(() => cut.Find(".now-card--paused"));
        _time.Advance(TimeSpan.FromMinutes(2));
        cut.WaitForAssertion(() => Assert.Contains("2 min ago", cut.Find(".batch__now").TextContent));
        Assert.Equal("15:00", cut.Find("[role=timer]").TextContent);
        Assert.Empty(cut.FindAll(".now-card__actions"));

        cut.Find(".comments__form input").Input("Dough is slow");
        cut.Find(".comments__form").Submit();

        cut.WaitForAssertion(() => Assert.Equal("Dough is slow", cut.Find(".comments__text").TextContent));
        Assert.Null(cut.Find(".comments__form input").GetAttribute("value"));

        cut.Find(".comments__row .ol-icon-btn").Click();
        cut.Find(".comments__row [role=menuitem].is-danger").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".comments__row")));
    }

    [Fact]
    public void Start_StageAlreadyRunningElsewhere_ShowsErrorAndReloads()
    {
        _api.Conflict = true;
        var cut = Render<BatchPage>(p => p.Add(page => page.Id, BatchId));
        cut.WaitForAssertion(() => cut.Find(".now-card__actions .ol-btn--primary"));
        var loadsBefore = _api.Loads;

        cut.Find(".now-card__actions .ol-btn--primary").Click();

        cut.WaitForAssertion(() => Assert.True(_api.Loads > loadsBefore));
    }

    [Fact]
    public void TwoRecipes_ByTime_ListsTheStagesOfBothRecipesInTheOrderOfTheirStart()
    {
        _api.AddSecondRecipe();
        var cut = Render<BatchPage>(p => p.Add(page => page.Id, BatchId));
        cut.WaitForAssertion(() => Assert.Equal(["Mix", "Bake", "Knead"], cut.FindAll(".plan-row__name b").Select(n => n.TextContent.Trim())));

        cut.FindAll(".plan .ol-segmented__opt").First(b => b.TextContent.Contains("By time", StringComparison.Ordinal)).Click();

        Assert.Equal(["Mix", "Knead", "Bake"], cut.FindAll(".plan-row__name b").Select(n => n.TextContent.Trim()));
        Assert.Equal(2, cut.FindAll(".plan__legend-row").Count);
        Assert.All(cut.FindAll(".plan-row__head .ol-visually-hidden"), status => Assert.Equal("Planned", status.TextContent));
    }

    [Fact]
    public void StageWithAVideo_PreviewPressed_ShowsThePlayerInTheMediaTabAndPlanReturnsThePlan()
    {
        _api.AddVideoToTheFirstStage();
        var cut = Render<BatchPage>(p => p.Add(page => page.Id, BatchId));
        cut.WaitForElement(".now-card__thumb").Click();

        cut.WaitForAssertion(() => Assert.Equal(StageMediaApiStub.LinkUrl, cut.Find(".media video").GetAttribute("src")));
        Assert.Equal("true", cut.Find("[role=tab]:nth-child(2)").GetAttribute("aria-selected"));
        Assert.Contains("How to mix", cut.Find(".media__caption").TextContent);
        Assert.Empty(cut.FindAll(".plan"));

        cut.Find(".now-card__actions .ol-btn--primary").Click();
        cut.WaitForElement(".now-card--running .now-card__actions .ol-btn--primary").Click();
        cut.WaitForAssertion(() => Assert.Contains("No photos or video", cut.Find(".media__empty").TextContent));

        cut.Find("[role=tab]").Click();
        Assert.NotEmpty(cut.FindAll(".plan-row"));
        Assert.Empty(cut.FindAll(".media"));
    }

    [Fact]
    public void BatchWithoutMedia_MediaTab_OffersTheRecipeEditor()
    {
        var cut = Render<BatchPage>(p => p.Add(page => page.Id, BatchId));
        cut.WaitForElement("[role=tab]:nth-child(2)").Click();

        Assert.Contains("No photos or video", cut.Find(".media__empty").TextContent);
        Assert.EndsWith("/edit", cut.Find(".media__empty a").GetAttribute("href"), StringComparison.Ordinal);
    }

    [Fact]
    public void MediaTab_FileChosenForTheCurrentStage_IsUploadedToItsRecipeStageAndShownOnTheCard()
    {
        _api.Stages[0] = _api.Stages[0] with { RecipeStageId = Guid.NewGuid() };
        _api.AddVideoToTheFirstStage();
        var cut = Render<BatchPage>(p => p.Add(page => page.Id, BatchId));
        cut.WaitForElement("[role=tab]:nth-child(2)").Click();

        cut.FindComponent<Microsoft.AspNetCore.Components.Forms.InputFile>()
            .UploadFiles(InputFileContent.CreateFromBinary([1, 2, 3], "crumb.png", contentType: "image/png"));

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".now-card__thumb").Count));
        Assert.Equal("1 video · 1 photo", cut.Find(".now-card__media-note").TextContent);
    }

    private sealed class Api : ProductionApiStub
    {
        private BatchDto _batch;

        public Api()
        {
            var start = DateTimeOffset.UnixEpoch;
            Stages =
            [
                new BatchStageDto(Guid.NewGuid(), 1, "Mix", "mix", 15, 20, start, start.AddMinutes(15), start.AddMinutes(20), null, null, StageStatuses.Pending, 0, false, null, null),
                new BatchStageDto(Guid.NewGuid(), 2, "Bake", "bake", 40, 45, start, start.AddMinutes(40), start.AddMinutes(45), null, null, StageStatuses.Pending, 0, false, null, null),
            ];
            _batch = new BatchDto(BatchId, "Saturday market", BatchStatuses.Planned, "manual", start, start.AddHours(1), start.AddHours(2), null, null,
                new DateOnly(2026, 11, 23), 8.94m, "EUR", null,
                [new BatchItemDto(Guid.NewGuid(), Guid.NewGuid(), "Country sourdough", 3, null, null, 1, null, 1, Stages)], null);
        }

        public List<BatchStageDto> Stages { get; }

        public void AddVideoToTheFirstStage()
        {
            Stages[0] = Stages[0] with { Media = [new StageMediaDto(Guid.NewGuid(), "video", "video/mp4", "How to mix", "/v", DateTimeOffset.UnixEpoch)] };
            _batch = _batch with { Items = [_batch.Items[0] with { Stages = [.. Stages] }] };
        }

        public void AddSecondRecipe()
        {
            var start = _batch.PlannedStartAt.AddMinutes(20);
            var knead = new BatchStageDto(Guid.NewGuid(), 1, "Knead", "mix", 10, 10, start, start.AddMinutes(10), start.AddMinutes(10), null, null, StageStatuses.Pending, 0, false, null, null);
            _batch = _batch with
            {
                Items =
                [
                    _batch.Items[0] with { Stages = [Stages[0], Stages[1] with { PlannedStartAt = start.AddMinutes(10) }] },
                    new BatchItemDto(Guid.NewGuid(), Guid.NewGuid(), "Rye loaf", 2, null, null, 1, null, 2, [knead]),
                ],
            };
        }

        public override Task<ApiResult<BatchDto>> SetPausedAsync(Guid batchId, bool paused, CancellationToken ct = default)
        {
            _batch = _batch with { PausedAt = paused ? DateTimeOffset.UnixEpoch.AddMinutes(5) : null };
            return Ok(_batch);
        }

        public override Task<ApiResult<BatchCommentDto>> AddCommentAsync(Guid batchId, string text, CancellationToken ct = default) =>
            Task.FromResult(ApiResult<BatchCommentDto>.Ok(new BatchCommentDto(Guid.NewGuid(), text, DateTimeOffset.UnixEpoch)));

        public override Task<ApiResult> DeleteCommentAsync(Guid batchId, Guid commentId, CancellationToken ct = default) =>
            Task.FromResult(ApiResult.Ok);

        public bool Conflict { get; set; }

        public int Loads { get; private set; }

        public (string Action, Guid StageId)? LastAction { get; private set; }

        public override Task<ApiResult<BatchDto>> GetBatchAsync(Guid id, CancellationToken ct = default)
        {
            Loads++;
            return Ok(_batch);
        }

        /// <summary>What the API does when the time of the last stage is over.</summary>
        public void FinishByTheClock() =>
            _batch = _batch with
            {
                Status = BatchStatuses.Done,
                Items = [_batch.Items[0] with { Stages = [.. Stages.Select(s => s with { Status = StageStatuses.Done })] }],
            };

        public override Task<ApiResult<BatchDto>> StageActionAsync(Guid batchId, Guid stageId, string action, StageActionRequest request, CancellationToken ct = default)
        {
            LastAction = (action, stageId);
            if (Conflict)
            {
                return Task.FromResult(ApiResult<BatchDto>.Fail(ApiError.FromStatus(409)));
            }

            var running = action == "complete"
                ? Stages[0] with { Status = StageStatuses.Done, ActualStartAt = DateTimeOffset.UnixEpoch, ActualEndAt = DateTimeOffset.UnixEpoch }
                : Stages[0] with { Status = StageStatuses.Running, ActualStartAt = DateTimeOffset.UnixEpoch };
            _batch = _batch with
            {
                Status = BatchStatuses.InProgress,
                Items = [_batch.Items[0] with { Stages = [running, Stages[1]] }],
            };
            return Ok(_batch);
        }
    }
}

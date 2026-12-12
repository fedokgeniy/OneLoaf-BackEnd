using OneLoaf.Web.Features.Production.Components;
using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.Shared.Ui;

namespace OneLoaf.Web.UnitTests.Production;

public sealed class CurrentStageCardTests : BunitContext
{
    [Fact]
    public void Render_PendingStage_OffersStartAndSkipAndRaisesThemWithTheStage()
    {
        var stage = Stage(StageStatuses.Pending);
        BatchStageDto? started = null;
        BatchStageDto? skipped = null;

        var cut = Render<CurrentStageCard>(p => p.Add(s => s.Stage, stage)
            .Add(s => s.Recipe, "Rye loaf")
            .Add(s => s.RecipeNo, 2)
            .Add(s => s.OnStart, (BatchStageDto s) => started = s)
            .Add(s => s.OnSkip, (BatchStageDto s) => skipped = s));
        cut.Find(".now-card__actions .ol-btn--primary").Click();

        Assert.Same(stage, started);
        Assert.Contains("Planned", cut.Find(".now-card__window").TextContent);
        Assert.Equal("Recipe 2: Rye loaf", cut.Find(".now-card__disc").GetAttribute("aria-label"));
        Assert.Contains("Fold every 30 minutes.", cut.Find(".now-card__how").TextContent);
        Assert.Empty(cut.FindAll("[role=timer]"));

        cut.Find("[aria-label='More actions for Bulk fermentation']").Click();
        cut.Find("[role=menuitem]").Click();
        Assert.Same(stage, skipped);
        Assert.Empty(cut.FindAll("[role=menu]"));
    }

    [Fact]
    public void Render_RunningStage_CountsDownOffersReadyAndAddsTheSliderMinutes()
    {
        var stage = Stage(StageStatuses.Running) with { ActualStartAt = DateTimeOffset.UnixEpoch, ExtendedMinutes = 30 };
        StageAdjustment? adjusted = null;
        BatchStageDto? completed = null;

        var cut = Render<CurrentStageCard>(p => p.Add(s => s.Stage, stage)
            .Add(s => s.Now, DateTimeOffset.UnixEpoch.AddHours(3).AddMinutes(35).AddSeconds(55))
            .Add(s => s.OnAdjust, (StageAdjustment a) => adjusted = a)
            .Add(s => s.OnComplete, (BatchStageDto s) => completed = s));

        Assert.Equal("1:24:05", cut.Find("[role=timer]").TextContent);
        Assert.Contains("You can finish it from", cut.Find(".now-card__time").TextContent);
        cut.Find(".now-card__actions .ol-btn--primary").Click();
        Assert.Same(stage, completed);

        cut.Render(p => p.Add(s => s.Now, DateTimeOffset.UnixEpoch.AddHours(6)));
        Assert.Equal("0:00", cut.Find("[role=timer]").TextContent);
        Assert.Contains("Time is over", cut.Find(".now-card__timer").TextContent);
        Assert.Equal("width: 100%", cut.Find(".now-card__bar-pos").GetAttribute("style"));

        cut.Find(".now-card__actions .ol-popover > .ol-btn--secondary").Click();
        cut.Find(".stage-adjust__slider").Input("45");
        Assert.Contains("+45 min", cut.Find(".stage-adjust__value").TextContent);
        cut.Find(".stage-adjust__buttons .ol-btn--primary").Click();

        Assert.Equal(new StageAdjustment(stage, 45), adjusted);
        Assert.Empty(cut.FindAll(".stage-adjust"));
    }

    [Fact]
    public void Render_StageWithMedia_ShowsAPreviewOfEachAndRaisesThePressedOne()
    {
        var video = new StageMediaDto(Guid.NewGuid(), "video", "video/mp4", "How to fold", "/v", DateTimeOffset.UnixEpoch);
        var photo = new StageMediaDto(Guid.NewGuid(), "photo", "image/jpeg", null, "/p", DateTimeOffset.UnixEpoch);
        var stage = Stage(StageStatuses.Pending) with { Media = [video, photo] };
        StageMediaDto? opened = null;

        var cut = Render<CurrentStageCard>(p => p.Add(s => s.Stage, stage)
            .Add(s => s.SelectedMediaId, photo.Id)
            .Add(s => s.OnOpenMedia, (StageMediaDto m) => opened = m));
        cut.Find("[aria-label='Video: How to fold']").Click();

        Assert.Same(video, opened);
        Assert.Equal("1 video · 1 photo", cut.Find(".now-card__media-note").TextContent);
        Assert.Equal("true", cut.Find("[aria-label='Photo']").GetAttribute("aria-pressed"));
    }

    [Fact]
    public void Viewer_MediaThatFailedToLoad_OffersToTryAgain()
    {
        var video = new StageMediaDto(Guid.NewGuid(), "video", "video/mp4", "How to fold", "/v", DateTimeOffset.UnixEpoch);
        StageMediaDto? retried = null;

        var cut = Render<StageMediaViewer>(p => p.Add(v => v.Stage, Stage(StageStatuses.Running) with { Media = [video] })
            .Add(v => v.Selected, video)
            .Add(v => v.Photos, new OneLoaf.Web.Shared.State.Photos.PhotosState(System.Collections.Immutable.ImmutableDictionary<string, string>.Empty))
            .Add(v => v.Failed, true)
            .Add(v => v.OnRetry, (StageMediaDto m) => retried = m));
        cut.Find("[role=alert] button").Click();

        Assert.Same(video, retried);
        Assert.Empty(cut.FindAll("video"));
    }

    private static BatchStageDto Stage(string status) =>
        new(Guid.NewGuid(), 2, "Bulk fermentation", "bulk", 240, 300, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(4),
            DateTimeOffset.UnixEpoch.AddHours(5), null, null, status, 0, false, null, null)
        { Instructions = "Fold every 30 minutes." };
}

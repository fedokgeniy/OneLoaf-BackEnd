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

        var cut = Render<CurrentStageCard>(p => p.Add(s => s.Stage, stage).Add(s => s.Number, 2)
            .Add(s => s.OnStart, (BatchStageDto s) => started = s)
            .Add(s => s.OnSkip, (BatchStageDto s) => skipped = s));
        cut.Find(".now-card__actions .ol-btn--primary").Click();

        Assert.Same(stage, started);
        Assert.Equal("Planned", cut.Find(".ol-badge").TextContent);
        Assert.Equal("2", cut.Find(".now-card__number").TextContent.Trim());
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
        Assert.Contains("You can finish it from", cut.Find(".now-card__hint").TextContent);
        cut.Find(".now-card__actions .ol-btn--primary").Click();
        Assert.Same(stage, completed);

        cut.Render(p => p.Add(s => s.Now, DateTimeOffset.UnixEpoch.AddHours(6)));
        Assert.Equal("0:00", cut.Find("[role=timer]").TextContent);
        Assert.Contains("Time is over", cut.Find(".now-card__timer").TextContent);

        cut.Find(".now-card__actions .ol-popover > .ol-btn--secondary").Click();
        cut.Find(".stage-adjust__slider").Input("45");
        Assert.Contains("+45 min", cut.Find(".stage-adjust__value").TextContent);
        cut.Find(".stage-adjust__buttons .ol-btn--primary").Click();

        Assert.Equal(new StageAdjustment(stage, 45), adjusted);
        Assert.Empty(cut.FindAll(".stage-adjust"));
    }

    private static BatchStageDto Stage(string status) =>
        new(Guid.NewGuid(), 2, "Bulk fermentation", "bulk", 240, 300, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(4),
            DateTimeOffset.UnixEpoch.AddHours(5), null, null, status, 0, false, null, null)
        { Instructions = "Fold every 30 minutes." };
}

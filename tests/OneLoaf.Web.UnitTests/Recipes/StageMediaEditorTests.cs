using OneLoaf.Web.Features.Recipes.Components;
using OneLoaf.Web.Shared.State.Media;
using OneLoaf.Web.Shared.State.Photos;
using OneLoaf.Web.Shared.Ui;

namespace OneLoaf.Web.UnitTests.Recipes;

public sealed class StageMediaEditorTests : BunitContext
{
    [Fact]
    public void Render_FileOfAStageThatIsNotStored_WaitsForTheSaveAndCanBeDropped()
    {
        var waiting = new StageMediaUpload(new PhotoFile([1], "fold.mp4", "video/mp4"), "How to fold");
        StageMediaUpload? dropped = null;

        var cut = Render<StageMediaEditor>(p => p.Add(e => e.StageName, "Bulk")
            .Add(e => e.Items, [])
            .Add(e => e.Pending, [waiting])
            .Add(e => e.Photos, new PhotosState(System.Collections.Immutable.ImmutableDictionary<string, string>.Empty))
            .Add(e => e.OnRemovePending, (StageMediaUpload u) => dropped = u));

        Assert.Contains("uploads when you save the recipe", cut.Find(".stage-media__item").TextContent);
        Assert.Single(cut.FindAll("input[type=file]"));
        cut.Find("[aria-label='Remove the video How to fold of Bulk']").Click();
        Assert.Same(waiting, dropped);
    }
}

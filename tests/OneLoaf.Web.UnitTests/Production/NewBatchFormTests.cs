using Microsoft.Extensions.Time.Testing;
using OneLoaf.Web.Features.Production.Models;
using OneLoaf.Web.Features.Production.Pages;
using OneLoaf.Web.Features.Production.State;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.Shared.Formatting;

namespace OneLoaf.Web.UnitTests.Production;

public sealed class NewBatchFormTests : BunitContext
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 23, 10, 0, 0, TimeSpan.Zero));
    private readonly Api _api = new();

    public NewBatchFormTests() => this.AddProductionFakes(_api, _time);

    [Fact]
    public void Submit_WithoutNameAndRecipe_ShowsWhatIsMissingAndSendsNothing()
    {
        var cut = Render<NewBatchPage>();
        cut.WaitForAssertion(() => cut.Find("form#batch-form"));

        cut.Find("form#batch-form").Submit();
        Assert.Contains("Enter a name.", cut.Markup);

        SetName("Saturday market");
        cut.Find("form#batch-form").Submit();

        Assert.Contains("Add a recipe and set the time first.", cut.Markup);
        Assert.Null(_api.Created);
    }

    [Theory]
    [InlineData("11:22")]
    [InlineData("11:22:00")]
    public void Time_AsTheBrowserFieldSendsIt_IsValidAndGivesTheMoment(string time)
    {
        var form = new BatchForm { Name = "Loaf", Date = "2026-12-09", Time = time };
        var errors = new List<System.ComponentModel.DataAnnotations.ValidationResult>();

        System.ComponentModel.DataAnnotations.Validator.TryValidateObject(
            form, new System.ComponentModel.DataAnnotations.ValidationContext(form), errors, validateAllProperties: true);

        Assert.DoesNotContain(errors, e => e.MemberNames.Contains(nameof(BatchForm.Time)));
        Assert.Equal(new TimeSpan(11, 22, 0), form.Moment()!.Value.TimeOfDay);

        Assert.True(BrowserInput.TryParseLocalDateTime($"2026-12-09T{time}", out var local));
        Assert.Equal(new DateTime(2026, 12, 9, 11, 22, 0), local);
    }

    [Fact]
    public void RemoveRecipe_SecondOfTwoWithAPreview_LeavesTheFirst()
    {
        var cut = Render<NewBatchPage>();
        cut.WaitForAssertion(() => cut.Find("form#batch-form"));
        SetName("Saturday market");
        AddRecipe(cut);
        AddRecipe(cut);
        Assert.Equal(2, cut.FindAll(".nb__chip").Count);

        // The preview of two recipes: its items are not saved yet and share the empty id.
        _time.Advance(NewBatchEffects.PreviewDelay);
        cut.WaitForAssertion(() => Assert.Contains("8.94 EUR", cut.Find(".nb__bar").TextContent));
        Button(cut, "Next: check the plan").Click();
        Assert.Equal(2, cut.FindAll(".nb__recipe").Count);

        cut.FindAll(".nb__chip-edit")[1].Click();
        Button(cut, "Remove").Click();

        Assert.Single(cut.FindAll(".nb__chip"));
    }

    [Fact]
    public void AddRecipe_PreviewsAfterTheDelayAndShowsApiFigures()
    {
        var cut = Render<NewBatchPage>();
        cut.WaitForAssertion(() => cut.Find("form#batch-form"));

        AddRecipe(cut);
        Assert.Equal(0, _api.Previews);
        _time.Advance(NewBatchEffects.PreviewDelay);

        cut.WaitForAssertion(() => Assert.Contains("8.94 EUR", cut.Find(".nb__bar").TextContent));
        Assert.Equal(1, _api.Previews);
    }

    [Fact]
    public void Save_ServerRejectsLoaves_ShowsMessageUnderTheRecipes()
    {
        _api.CreateError = ApiError.FromProblem(new ProblemDetailsDto("https://oneloaf.app/problems/validation", "Invalid", 400, null, null,
            new Dictionary<string, string[]> { ["items[0].loaves"] = ["Too many loaves for the oven."] }, null, null), 400, null, null);
        var cut = Render<NewBatchPage>();
        cut.WaitForAssertion(() => cut.Find("form#batch-form"));
        SetName("Saturday market");
        AddRecipe(cut);
        _time.Advance(NewBatchEffects.PreviewDelay);
        cut.WaitForAssertion(() => Assert.Contains("8.94 EUR", cut.Find(".nb__bar").TextContent));
        Button(cut, "Next: check the plan").Click();
        Assert.Null(_api.Created);

        cut.Find("form#batch-form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Too many loaves for the oven.", cut.Find(".nb__step").TextContent));
        Assert.Equal("Saturday market", _api.Created!.Name);
        Assert.Equal(1, _api.Created.Items[0].Loaves);
    }

    [Fact]
    public void ReadyBy_PlansAtTheLatestCommonStart()
    {
        var cut = Render<NewBatchPage>();
        cut.WaitForAssertion(() => cut.Find("form#batch-form"));
        AddRecipe(cut);

        cut.FindAll(".ol-segmented__opt")[1].Click();
        _time.Advance(NewBatchEffects.PreviewDelay);

        cut.WaitForAssertion(() => Assert.NotNull(_api.LastReadyAt));
        // The stub's window for the ready-by time is [readyAt − 18 h, readyAt − 15 h]: the latest start is readyAt − 15 h.
        cut.WaitForAssertion(() => Assert.Equal(_api.LastReadyAt!.Value.AddHours(-15), _api.LastPreview!.PlannedStartAt));
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<NewBatchPage> cut, string text) =>
        cut.FindAll("button").Single(b => b.TextContent.Trim() == text);

    private static void AddRecipe(IRenderedComponent<NewBatchPage> cut)
    {
        Button(cut, "Add recipe").Click();
        cut.Find("dialog select").Change(ProductionApiStub.Country.Id.ToString());
        Button(cut, "Add").Click();
    }

    private void SetName(string name)
    {
        var title = Render<Microsoft.AspNetCore.Components.Sections.SectionOutlet>(p => p.Add(x => x.SectionName, OneLoaf.Web.Shared.Ui.PageTitleSection.Name));
        title.Find("input.batch-name").Change(name);
    }

    private sealed class Api : ProductionApiStub
    {
        public int Previews { get; private set; }

        public BatchRequest? LastPreview { get; private set; }

        public DateTimeOffset? LastReadyAt { get; private set; }

        public BatchRequest? Created { get; private set; }

        public ApiError? CreateError { get; set; }

        public override Task<ApiResult<BatchDto>> PreviewAsync(BatchRequest request, CancellationToken ct = default)
        {
            Previews++;
            LastPreview = request;
            return base.PreviewAsync(request, ct);
        }

        public override Task<ApiResult<StartWindowDto>> GetStartWindowAsync(Guid recipeId, DateTimeOffset readyAt, CancellationToken ct = default)
        {
            LastReadyAt = readyAt;
            return base.GetStartWindowAsync(recipeId, readyAt, ct);
        }

        public override Task<ApiResult<BatchDto>> CreateBatchAsync(BatchRequest request, CancellationToken ct = default)
        {
            Created = request;
            return CreateError is null ? base.CreateBatchAsync(request, ct) : Task.FromResult(ApiResult<BatchDto>.Fail(CreateError));
        }
    }
}

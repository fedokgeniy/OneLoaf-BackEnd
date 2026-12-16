using OneLoaf.Web.Features.Recipes.Pages;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts.Core;

namespace OneLoaf.Web.UnitTests.Recipes;

public sealed class KitchenPageTests : BunitContext
{
    private readonly Catalog _catalog = new();

    public KitchenPageTests() => this.AddRecipesFakes(new RecipesApiStub(), _catalog);

    [Fact]
    public void FirstVisit_NotSavedYet_ShowsDefaultsAndSavesTheForm()
    {
        var cut = Render<KitchenPage>();
        cut.WaitForAssertion(() => Assert.Contains("Not set up yet.", cut.Find(".ol-alert").TextContent));

        cut.FindAll("button").First(b => b.TextContent.Contains("Add oven", StringComparison.Ordinal)).Click();
        cut.FindAll("button").First(b => b.TextContent.Contains("Add mixer", StringComparison.Ordinal)).Click();
        cut.FindAll("input[inputmode=numeric]")[0].Change("4");
        cut.FindAll("input[inputmode=decimal]")[0].Change("2.5");
        cut.FindAll("input[inputmode=numeric]")[1].Change("30");
        cut.FindAll("input[inputmode=decimal]")[2].Change("4");
        cut.Find("button[aria-label='More for Oven 2: move, remove']").Click();
        cut.FindAll("button[role=menuitem]").First(b => b.TextContent == "Remove").Click();
        cut.Find("form#kitchen-form").Submit();

        cut.WaitForAssertion(() => Assert.NotNull(_catalog.Saved));
        var oven = Assert.Single(_catalog.Saved!.Ovens);
        Assert.Equal(new OvenRequest(null, "Oven", 4, 2.5m, 30), oven);
        Assert.Equal(new MixerRequest(null, "Mixer", 4m), Assert.Single(_catalog.Saved.Mixers));
        Assert.Equal(0m, _catalog.Saved.PackagingCostPerLoaf);
        Assert.Equal("EUR", _catalog.Saved.Currency);
        Assert.False(string.IsNullOrWhiteSpace(_catalog.Saved.TimeZone));
    }

    [Fact]
    public void Submit_LossAboveHundred_ShowsFieldErrorAndSendsNothing()
    {
        var cut = Render<KitchenPage>();
        cut.WaitForAssertion(() => cut.Find("form#kitchen-form"));

        var loss = cut.FindAll("input[inputmode=decimal]")[3];
        loss.Change("150");
        cut.Find("form#kitchen-form").Submit();

        Assert.Contains("Fix 1 field to save the settings", cut.Markup);
        Assert.Contains("Expected loss: Enter 0 to 100 %.", cut.Markup);
        Assert.Null(_catalog.Saved);
    }

    private sealed class Catalog : CatalogApiStub
    {
        public KitchenSettingsRequest? Saved { get; private set; }

        public override Task<ApiResult<KitchenSettingsDto>> GetKitchenAsync(CancellationToken ct = default) =>
            Task.FromResult(ApiResult<KitchenSettingsDto>.Fail(ApiError.FromStatus(404)));

        public override Task<ApiResult<KitchenSettingsDto>> SaveKitchenAsync(KitchenSettingsRequest request, CancellationToken ct = default)
        {
            Saved = request;
            return Task.FromResult(ApiResult<KitchenSettingsDto>.Ok(new KitchenSettingsDto(
                [.. request.Ovens.Select(o => new OvenDto(Guid.NewGuid(), o.Name, o.CapacityLoaves, o.PowerKw, o.PreheatMinutes))],
                [.. request.Mixers.Select(m => new MixerDto(Guid.NewGuid(), m.Name, m.BowlCapacityKg))],
                request.ElectricityTariffPerKwh, request.PackagingCostPerLoaf, request.LossRatePercent,
                request.LaborRatePerHour, request.Currency, request.TimeZone, DateTimeOffset.UnixEpoch)));
        }
    }
}

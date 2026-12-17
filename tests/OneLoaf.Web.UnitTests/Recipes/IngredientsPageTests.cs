using OneLoaf.Web.Features.Recipes.Pages;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts;
using OneLoaf.Web.Shared.Contracts.Core;

namespace OneLoaf.Web.UnitTests.Recipes;

public sealed class IngredientsPageTests : BunitContext
{
    private static readonly IngredientDto Flour = new(Guid.NewGuid(), "Bread flour", "flour", "g", null, "Bread flour T550", 12.8m,
        new CurrentPriceDto(1.35m, 1000m, 0.00135m, "EUR", new DateOnly(2026, 11, 1)), DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    private static readonly IngredientDto Seeds = new(Guid.NewGuid(), "Sunflower seeds", "flour", "g", null, null, null, null,
        DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    private readonly Catalog _catalog = new();

    public IngredientsPageTests() => this.AddRecipesFakes(new RecipesApiStub(), _catalog);

    [Fact]
    public void Select_Ingredient_ShowsPriceHistoryWithChange()
    {
        var cut = Render<IngredientsPage>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".ingredients__row").Count));
        Assert.Contains("1.35 EUR/kg", cut.FindAll(".ingredients__row")[0].TextContent);
        Assert.Contains("No price", cut.FindAll(".ingredients__row")[1].TextContent);

        cut.FindAll(".ingredients__row")[0].Click();

        cut.WaitForAssertion(() => Assert.Contains("+12.5 %", cut.Find(".ingredients__card table").TextContent));
        Assert.Contains("12.8 %", cut.Find(".ingredients__flour").TextContent);
        Assert.Contains("Current", cut.Find(".ingredients__card table").TextContent);
        Assert.Equal("true", cut.FindAll(".ingredients__row")[0].GetAttribute("aria-current"));
    }

    [Fact]
    public void PriceFilter_NoPrice_KeepsTheUnpricedRowsAndOffersToAddAPrice()
    {
        var cut = Render<IngredientsPage>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".ingredients__row").Count));

        cut.FindAll(".ingredients__segment")[2].Click();

        Assert.Equal("Sunflower seeds", cut.Find(".ingredients__row .ingredients__open").TextContent);
        Assert.Contains("1 of 2 ingredients have no price.", cut.Find(".ingredients__notice").TextContent);
        cut.Find(".ingredients__add-price").Click();
        Assert.Contains("From now on the stock of Sunflower seeds is kept", cut.Find("#record-form").TextContent);
    }

    [Fact]
    public void EditPrice_DateAlreadyHasPrice_ShowsConflictUnderTheDate()
    {
        var cut = Render<IngredientsPage>();
        cut.WaitForAssertion(() => cut.FindAll(".ingredients__row")[0].Click());
        cut.WaitForAssertion(() => cut.Find("#ingredient-panel-prices table"));

        cut.FindAll("#ingredient-panel-prices button[aria-label^='More for the price']")[0].Click();
        cut.Find("#ingredient-panel-prices button[role=menuitem]").Click();
        cut.Find("#price-edit-form input[inputmode=decimal]").Change("1.40");
        cut.Find("#price-edit-form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("A price for this date already exists.", cut.Find("#price-edit-form").TextContent));
        Assert.Equal(1.40m, _catalog.LastPrice!.Price);
    }

    private sealed class Catalog : CatalogApiStub
    {
        public PriceRequest? LastPrice { get; private set; }

        public override Task<ApiResult<PagedResult<IngredientDto>>> ListIngredientsAsync(string? search, string? category, int page, int pageSize, CancellationToken ct = default) =>
            Task.FromResult(ApiResult<PagedResult<IngredientDto>>.Ok(new PagedResult<IngredientDto>([Flour, Seeds], 1, pageSize, 2)));

        public override Task<ApiResult<IReadOnlyList<PriceDto>>> GetPricesAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(ApiResult<IReadOnlyList<PriceDto>>.Ok(
            [
                new PriceDto(Guid.NewGuid(), 1.35m, 1000m, 0.00135m, "EUR", new DateOnly(2026, 11, 1), 12.5m),
                new PriceDto(Guid.NewGuid(), 1.20m, 1000m, 0.0012m, "EUR", new DateOnly(2026, 10, 1), null),
            ]));

        public override Task<ApiResult<PriceDto>> UpdatePriceAsync(Guid id, Guid priceId, PriceRequest request, CancellationToken ct = default)
        {
            LastPrice = request;
            return Task.FromResult(ApiResult<PriceDto>.Fail(ApiError.FromProblem(new ProblemDetailsDto(
                "https://oneloaf.app/problems/conflict", "Conflict", 409, "A price for this date already exists.", null, null, null, null), 409, null, null)));
        }
    }
}

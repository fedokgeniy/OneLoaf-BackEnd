using System.Globalization;
using Fluxor;
using Microsoft.AspNetCore.Components;
using OneLoaf.Web.Features.Recipes.Models;
using OneLoaf.Web.Features.Recipes.State;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.Shared.Formatting;
using OneLoaf.Web.Shared.State;
using OneLoaf.Web.Shared.Ui;

namespace OneLoaf.Web.Features.Recipes.Pages;

/// <summary>
/// <c>/recipes/{id}</c> (US-06, US-11, US-14–18, US-47–49): the recipe with the calculator. Phones and tablets show one
/// section per tab (Calculator-Phone, Calculator-Tablet); desktops show recipe and calculator side by side
/// (Calculator-Desktop). Every figure is an API response.
/// </summary>
public sealed partial class RecipeDetailPage
{
    private static readonly IReadOnlyList<TabItem> Tabs =
    [
        new("ingredients", L.T("Ingredients")),
        new("stages", L.T("Stages")),
        new("cost", L.T("Cost")),
        new("timeline", L.T("Timeline")),
    ];

    private string _tab = "cost";
    private VariantForm? _variantForm;
    private ApiError? _variantError;
    private CostLineDto? _recordFor;
    private IngredientRecordForm _recordForm = new();
    private ApiError? _recordError;

    [Inject]
    private IState<CatalogState> Catalog { get; set; } = default!;

    [Inject]
    private IState<RecipeDetailState> State { get; set; } = default!;

    [Inject]
    private IDispatcher Dispatcher { get; set; } = default!;

    [Inject]
    private TimeProvider Time { get; set; } = default!;

    [Inject]
    private IState<RecipeEditorState> Editor { get; set; } = default!;

    /// <summary>Recipe id from the route.</summary>
    [Parameter]
    public Guid Id { get; set; }

    private ProductionFiguresDto? Figures => State.Value.Figures.Value;

    private TimelineDto? Timeline => State.Value.Timeline.Value;

    private bool IsCalculating =>
        State.Value.Cost is Loadable<CostBreakdownDto>.Loading || State.Value.Figures is Loadable<ProductionFiguresDto>.Loading;

    private string? TotalText => State.Value.Cost.Value switch
    {
        { Total: { } total, Currency: var currency } => DisplayFormat.Money(total, currency),
        { } => L.T("incomplete"),
        null => null,
    };

    private string? KneadingText => Figures switch
    {
        { KneadingCycles: { } cycles } => L.N(cycles, "{0} cycle", "{0} cycles"),
        { } => "—",
        null => null,
    };

    private string? ReadyText => Timeline is { } t ? DisplayFormat.TimeWindow(t.ReadyFrom, t.ReadyTo, t.Start) : null;

    private string AsOfValue => State.Value.AsOf?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;

    private string StartValue =>
        State.Value.TimelineStart?.ToLocalTime().ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture) ?? string.Empty;

    [Inject]
    private IState<RecipePhotoState> Photo { get; set; } = default!;

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        base.OnInitialized();
        SubscribeToAction<RecipeSaveFailed>(a => _variantError = a.Error);
        SubscribeToAction<RecipeSaved>(_ => _variantForm = null);
        SubscribeToAction<StockChanged>(_ =>
        {
            if (_recordFor is not null)
            {
                _recordFor = null;
                Reload();
            }
        });
        SubscribeToAction<CatalogCommandFailed>(failed =>
        {
            if (_recordFor is not null && failed.Command == nameof(AddRecord))
            {
                _recordError = failed.Error;
            }
        });
        SubscribeToAction<RecipeLoaded>(loaded => Dispatcher.Dispatch(new LoadRecipePhoto(loaded.Recipe.Id, loaded.Recipe.HasPhoto)));
    }

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        if (State.Value.RecipeId != Id || State.Value.Recipe is Loadable<RecipeDto>.NotAsked)
        {
            Dispatcher.Dispatch(new OpenRecipe(Id, NextFullHour()));
        }
        else if (State.Value.Recipe.Value is { } recipe)
        {
            Dispatcher.Dispatch(new LoadRecipePhoto(recipe.Id, recipe.HasPhoto));
        }
    }

    private static IEnumerable<RecipeIngredientDto> Flours(RecipeDto recipe) =>
        recipe.Ingredients.Where(i => i.ProteinPercent is not null);

    private static string MissingText(CostBreakdownDto cost) => cost.MissingPrices.Count switch
    {
        0 => L.T("Cost incomplete"),
        var n => L.N(n, "{0} price missing", "{0} prices missing"),
    };

    private static string? ErrorOf<T>(Loadable<T> value) =>
        value is Loadable<T>.Failed { Error: var error } ? ShortError(error) : null;

    private static string ShortError(ApiError error) => error.Kind switch
    {
        ApiErrorKind.BusinessRule => error.Message,
        ApiErrorKind.Network => L.T("offline"),
        _ => L.T("not available"),
    };

    /// <summary>Panels outside the selected tab are hidden on phones and tablets only (CSS shows all on desktop).</summary>
    private string PanelClass(string tab) => tab == _tab ? "recipe__panel" : "recipe__panel recipe__panel--inactive";

    private void OpenVariantDialog(RecipeDto recipe)
    {
        _variantError = null;
        _variantForm = new VariantForm { Title = L.T("{0} (variant)", recipe.Title) };
    }

    private void CreateVariant(RecipeDto recipe)
    {
        if (Editor.Value.Busy || _variantForm?.Title is not { } title)
        {
            return;
        }

        _variantError = null;
        Dispatcher.Dispatch(new CreateVariant(recipe.Id, title));
    }

    private IReadOnlyList<SelectOption> RecordCurrencies =>
        Catalog.Value.Reference.Value?.Currencies.Select(c => new SelectOption(c.Code, c.Code)).ToList()
        ?? [new SelectOption(_recordForm.Currency ?? "EUR", _recordForm.Currency ?? "EUR")];

    private void OpenRecord(CostLineDto line, string currency)
    {
        _recordError = null;
        _recordForm = new IngredientRecordForm
        {
            Currency = currency,
            Date = Time.GetLocalNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
        _recordFor = line;
        if (Catalog.Value.Reference.Value is null)
        {
            Dispatcher.Dispatch(new LoadIngredients(Catalog.Value.Search, Catalog.Value.Category));
        }
    }

    private void SaveRecord()
    {
        if (!Catalog.Value.Busy && _recordFor is { IngredientId: { } ingredientId })
        {
            _recordError = null;
            Dispatcher.Dispatch(new AddRecord(ingredientId, _recordForm.ToRequest()));
        }
    }

    private void Reload() => Dispatcher.Dispatch(new OpenRecipe(Id, State.Value.TimelineStart ?? NextFullHour()));

    private void OnAsOfChanged(ChangeEventArgs e) =>
        Dispatcher.Dispatch(new ChangeAsOf(
            DateOnly.TryParseExact(e.Value as string, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? date
                : null));

    private void OnStartChanged(ChangeEventArgs e)
    {
        if (BrowserInput.TryParseLocalDateTime(e.Value as string, out var local))
        {
            Dispatcher.Dispatch(new ChangeTimelineStart(new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local))));
        }
    }

    /// <summary>Default start of the timeline: the next full hour in the user's time zone.</summary>
    private DateTimeOffset NextFullHour()
    {
        var now = Time.GetLocalNow();
        var hour = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, now.Offset);
        return hour.AddHours(1);
    }

    // Cost lines with an amount, largest first; the total line is the table's last row, not a bar.
    private static IReadOnlyList<BarDatum> CostBars(CostBreakdownDto cost) =>
        [.. cost.Lines.Where(l => l.Type != CostLineTypes.Total && l.Amount is > 0).OrderByDescending(l => l.Amount)
            .Select(l => new BarDatum(L.T(l.Description), l.Amount!.Value, DisplayFormat.Money(l.Amount.Value, cost.Currency)))];
}

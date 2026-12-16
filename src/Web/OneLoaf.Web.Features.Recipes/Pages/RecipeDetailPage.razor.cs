using System.Globalization;
using Fluxor;
using Microsoft.AspNetCore.Components;
using OneLoaf.Web.Features.Recipes.Models;
using OneLoaf.Web.Features.Recipes.State;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.Shared.Formatting;
using OneLoaf.Web.Shared.State;
using OneLoaf.Web.Shared.State.Media;
using OneLoaf.Web.Shared.State.Photos;
using OneLoaf.Web.Shared.Ui;

namespace OneLoaf.Web.Features.Recipes.Pages;

/// <summary>
/// <c>/recipes/{id}</c> (US-06, US-09, US-11, US-14–18, US-47–49, US-52): the photos and videos of the recipe, the plan
/// block (loaves, start, ready window, cost), the ingredients with their cost and the stages with their times. Every
/// figure is an API response.
/// </summary>
public sealed partial class RecipeDetailPage
{
    private static readonly IReadOnlyList<SegmentOption<bool>> StartModes =
    [
        new(false, L.T("Start at")),
        new(true, L.T("Ready by")),
    ];

    private VariantForm? _variantForm;
    private ApiError? _variantError;
    private CostLineDto? _recordFor;
    private IngredientRecordForm _recordForm = new();
    private ApiError? _recordError;
    private int? _viewer;
    private bool _startOpen;
    private bool _byReady;
    private string? _startValue;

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

    [Inject]
    private IState<RecipePhotoState> Photo { get; set; } = default!;

    [Inject]
    private IState<PhotosState> Photos { get; set; } = default!;

    [Inject]
    private IState<StageMediaState> Media { get; set; } = default!;

    [Inject]
    private NavigationManager Navigation { get; set; } = default!;

    /// <summary>Recipe id from the route.</summary>
    [Parameter]
    public Guid Id { get; set; }

    private IReadOnlyList<SelectOption> RecordCurrencies =>
        Catalog.Value.Reference.Value?.Currencies.Select(c => new SelectOption(c.Code, c.Code)).ToList()
        ?? [new SelectOption(_recordForm.Currency ?? "EUR", _recordForm.Currency ?? "EUR")];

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
        SubscribeToAction<RecipeLoaded>(loaded => LoadPictures(loaded.Recipe));
        SubscribeToAction<StartWindowLoaded>(loaded =>
        {
            if (loaded.Window is Loadable<StartWindowDto>.Loaded)
            {
                _startOpen = false;
            }
        });
    }

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        if (State.Value.RecipeId != Id || State.Value.Recipe is Loadable<RecipeDto>.NotAsked)
        {
            _viewer = null;
            Dispatcher.Dispatch(new OpenRecipe(Id));
        }
        else if (State.Value.Recipe.Value is { } recipe)
        {
            LoadPictures(recipe);
        }
    }

    private static string MissingText(CostBreakdownDto cost) => cost.MissingPrices.Count switch
    {
        0 => L.T("Cost incomplete"),
        var n => L.N(n, "{0} price missing", "{0} prices missing"),
    };

    private void LoadPictures(RecipeDto recipe)
    {
        Dispatcher.Dispatch(new LoadRecipePhoto(recipe.Id, recipe.HasPhoto));
        if (recipe.Stages.SelectMany(s => s.Media).ToList() is { Count: > 0 } media)
        {
            Dispatcher.Dispatch(new LoadStagePhotos(media));
        }
    }

    private List<RecipeMediaItem> MediaItems(RecipeDto recipe)
    {
        var items = new List<RecipeMediaItem>();
        if (Photo.Value.RecipeId == recipe.Id && (Photo.Value.Src is not null || Photo.Value.Loading))
        {
            items.Add(new RecipeMediaItem(null, false, L.T("Photo of {0}", recipe.Title), Photo.Value.Src));
        }

        foreach (var stage in recipe.Stages.OrderBy(s => s.SortOrder))
        {
            foreach (var item in stage.Media)
            {
                var label = item.IsVideo ? L.T("Video: {0}", item.Caption ?? stage.Name) : L.T("Photo: {0}", item.Caption ?? stage.Name);
                items.Add(new RecipeMediaItem(item.Id, item.IsVideo, label, item.IsVideo ? null : Photos.Value.For(PhotoKeys.StageMedia(item.Id))));
            }
        }

        return items;
    }

    private void OpenViewer(int index)
    {
        if (State.Value.Recipe.Value is { } recipe)
        {
            ShowMedia(MediaItems(recipe), index);
        }
    }

    private void ShowMedia(List<RecipeMediaItem> media, int index)
    {
        if (index < 0 || index >= media.Count)
        {
            return;
        }

        _viewer = index;
        var item = media[index];
        if (item.MediaId is not { } id)
        {
            return;
        }

        if (item.IsVideo)
        {
            if (Media.Value.LinkFor(id, Time.GetUtcNow()) is null)
            {
                Dispatcher.Dispatch(new OpenStageVideo(id));
            }
        }
        else if (item.Src is null && State.Value.Recipe.Value?.Stages.SelectMany(s => s.Media).FirstOrDefault(m => m.Id == id) is { } photo)
        {
            Dispatcher.Dispatch(new LoadStagePhotos([photo]));
        }
    }

    private string? ViewerVideo(List<RecipeMediaItem> media) =>
        _viewer is { } i && i < media.Count && media[i] is { IsVideo: true, MediaId: { } id } ? Media.Value.LinkFor(id, Time.GetUtcNow()) : null;

    private bool ViewerFailed(List<RecipeMediaItem> media) =>
        _viewer is { } i && i < media.Count && media[i].MediaId is { } id && Media.Value.Failed.Contains(id);

    private void OpenStartDialog()
    {
        _byReady = false;
        _startValue = (State.Value.TimelineStart ?? NextFullHour()).ToLocalTime().ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);
        _startOpen = true;
    }

    private void ApplyStart()
    {
        if (!BrowserInput.TryParseLocalDateTime(_startValue, out var local))
        {
            return;
        }

        var chosen = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        if (_byReady)
        {
            Dispatcher.Dispatch(new PlanReadyBy(chosen));
        }
        else
        {
            Dispatcher.Dispatch(new ChangeTimelineStart(chosen));
            _startOpen = false;
        }
    }

    private void RetryTimeline()
    {
        if (State.Value.TimelineStart is { } start)
        {
            Dispatcher.Dispatch(new ChangeTimelineStart(start));
        }
    }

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

    private void OpenRecord(CostLineDto line, string? currency)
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

    private void Reload() => Dispatcher.Dispatch(new OpenRecipe(Id, State.Value.TimelineStart));

    private DateTimeOffset NextFullHour()
    {
        var now = Time.GetLocalNow();
        return new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, now.Offset).AddHours(1);
    }
}

using Fluxor;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;
using OneLoaf.Web.Features.Recipes.Models;
using OneLoaf.Web.Features.Recipes.State;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.Shared.Formatting;
using OneLoaf.Web.Shared.Forms;
using OneLoaf.Web.Shared.State;
using OneLoaf.Web.Shared.State.Media;
using OneLoaf.Web.Shared.State.Photos;
using OneLoaf.Web.Shared.Ui;

namespace OneLoaf.Web.Features.Recipes.Pages;

/// <summary>
/// <c>/recipes/new</c>, <c>/recipes/{id}/edit</c> (US-05, US-09, US-10): the title, the photo, the yield and the notes,
/// then the ingredient rows and the stages, reordered by dragging or from the menu of a row. One Save sends everything;
/// what blocks it is listed above the form and shown at the field, server errors included
/// (<c>stages[0].maxDurationMinutes</c>). Leaving with unsaved changes asks first. Archive, restore and delete for an
/// existing recipe.
/// </summary>
public sealed partial class RecipeEditorPage
{
    private RecipeForm? _form;
    private Guid? _formFor;
    private bool _formReady;
    private ServerValidation? _server;
    private static readonly string[] IngredientFields = [nameof(IngredientLineForm.IngredientId), nameof(IngredientLineForm.Quantity)];

    private static readonly string[] StageFields =
    [
        nameof(StageLineForm.Name), nameof(StageLineForm.StageTypeCode), nameof(StageLineForm.MinDurationMinutes),
        nameof(StageLineForm.MaxDurationMinutes), nameof(StageLineForm.ActiveMinutes), nameof(StageLineForm.TemperatureC),
        nameof(StageLineForm.Instructions),
    ];

    private readonly Dictionary<IngredientLineForm, Components.IngredientLineEditor> _ingredientRows = [];
    private readonly Dictionary<StageLineForm, Components.StageLineEditor> _stageRows = [];
    private EditContext? _context;
    private List<Issue> _issues = [];
    private string? _issuesReference;
    private ApiError? _saveError;
    private bool _dirty;
    private bool _leaving;
    private string? _leaveTo;
    private ElementReference _ingredientList;
    private ElementReference _stageList;
    private IJSObjectReference? _reorder;
    private DotNetObjectReference<RecipeEditorPage>? _self;
    private bool _reorderAttached;
    private ElementReference _barTitle;
    private ElementReference _pageTitle;
    private bool _confirmDelete;
    private IReadOnlyList<SelectOption> _ingredientOptions = [];
    private IReadOnlyList<SelectOption> _stageTypeOptions = [];
    private IngredientForm? _newIngredient;
    private ApiError? _newIngredientError;
    private bool _creatingIngredient;
    private bool _flourOpen;
    private bool _savingFlour;
    private ApiError? _flourError;

    [Inject]
    private IState<RecipePhotoState> Photo { get; set; } = default!;

    [Inject]
    private IState<StageMediaState> Media { get; set; } = default!;

    [Inject]
    private IState<PhotosState> Photos { get; set; } = default!;

    [Inject]
    private IState<RecipeEditorState> State { get; set; } = default!;

    [Inject]
    private IDispatcher Dispatcher { get; set; } = default!;

    [Inject]
    private NavigationManager Navigation { get; set; } = default!;

    [Inject]
    private IJSRuntime JS { get; set; } = default!;

    /// <summary>An ingredient row was dragged from one position to another.</summary>
    [JSInvokable]
    public void ReorderIngredients(int from, int to) => Reorder(_form?.Ingredients, from, to);

    /// <summary>A stage was dragged from one position to another.</summary>
    [JSInvokable]
    public void ReorderStages(int from, int to) => Reorder(_form?.Stages, from, to);

    /// <summary>Recipe id; null for a new recipe.</summary>
    [Parameter]
    public Guid? Id { get; set; }

    private string PageTitle => Id is null ? L.T("New recipe") : L.T("Edit recipe");

    private bool TitleInvalid =>
        _context is not null && _form is not null && _context.GetValidationMessages(new FieldIdentifier(_form, nameof(RecipeForm.Title))).Any();

    private string BackHref => Id is { } id ? $"recipes/{id}" : "recipes";

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        base.OnInitialized();
        SubscribeToAction<RecipeSaveFailed>(a => ShowServerError(a.Error));
        SubscribeToAction<RecipeCommandFailed>(_ => _leaving = false);
        SubscribeToAction<EditorIngredientCreated>(OnIngredientCreated);
        SubscribeToAction<FlourSaved>(OnFlourSaved);
        SubscribeToAction<CatalogCommandFailed>(OnFlourFailed);
        SubscribeToAction<EditorIngredientFailed>(OnIngredientFailed);
    }

    private IReadOnlyList<SelectOption> CategoryOptions =>
        State.Value.Data.Value?.Categories?.Select(c => new SelectOption(c.Code, L.T(c.Name))).ToList() ?? [];

    private IReadOnlyList<SelectOption> UnitOptions =>
        State.Value.Data.Value?.Units?.Select(u => new SelectOption(u.Code, $"{L.T(u.Name)} ({L.Unit(u.Code)})")).ToList() ?? [];

    private IReadOnlyList<SelectOption> FlourOptions =>
        State.Value.Data.Value?.Flours?.Select(f => new SelectOption(f.Id.ToString(), f.ProteinPercent is { } p ? $"{f.Name} · {DisplayFormat.Percent(p)}" : f.Name)).ToList() ?? [];

    private IReadOnlyList<SelectOption> FlourTypeOptions =>
        State.Value.Data.Value?.FlourTypes?.Select(t => new SelectOption(t.Code, L.T(t.Name))).ToList() ?? [];

    private bool IsFlourCategory(string? code) => State.Value.Data.Value?.Categories?.FirstOrDefault(c => c.Code == code)?.IsFlour == true;

    private void OpenFlourForm()
    {
        _flourError = null;
        _flourOpen = true;
    }

    private void SaveFlour(FlourRequest request)
    {
        if (_savingFlour)
        {
            return;
        }

        _flourError = null;
        _savingFlour = true;
        Dispatcher.Dispatch(new SaveFlour(null, request));
    }

    private void OnFlourSaved(FlourSaved saved)
    {
        _savingFlour = false;
        _flourOpen = false;
        if (saved.Created && _newIngredient is not null)
        {
            _newIngredient.FlourId = saved.Flour.Id.ToString();
        }

        StateHasChanged();
    }

    private void OnFlourFailed(CatalogCommandFailed failed)
    {
        if (failed.Command == nameof(Recipes.State.SaveFlour))
        {
            _savingFlour = false;
            _flourError = failed.Error;
            StateHasChanged();
        }
    }

    private void OpenNewIngredient()
    {
        _newIngredientError = null;
        _newIngredient = new IngredientForm();
    }

    private void CreateIngredient()
    {
        if (_creatingIngredient || _newIngredient is null)
        {
            return;
        }

        _newIngredientError = null;
        _creatingIngredient = true;
        Dispatcher.Dispatch(new CreateEditorIngredient(_newIngredient.ToRequest(IsFlourCategory(_newIngredient.CategoryCode))));
    }

    /// <summary>The new ingredient becomes selectable and gets a line of its own, ready for the quantity.</summary>
    private void OnIngredientCreated(EditorIngredientCreated created)
    {
        _creatingIngredient = false;
        _newIngredient = null;
        var ingredient = created.Ingredient;
        _ingredientOptions = [.. _ingredientOptions.Append(new SelectOption(ingredient.Id.ToString(), $"{ingredient.Name} ({L.Unit(ingredient.UnitCode)})"))
            .OrderBy(o => o.Text, StringComparer.CurrentCultureIgnoreCase)];
        _form?.Ingredients.Add(new IngredientLineForm { IngredientId = ingredient.Id.ToString() });
        _dirty = true;
        StateHasChanged();
    }

    private void OnIngredientFailed(EditorIngredientFailed failed)
    {
        _creatingIngredient = false;
        _newIngredientError = failed.Error;
        StateHasChanged();
    }

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        if (!_formReady || _formFor != Id)
        {
            _form = null;
            _context = null;
            _dirty = false;
            _leaving = false;
            _issues = [];
            _saveError = null;
            _reorderAttached = false;
            _ingredientRows.Clear();
            _stageRows.Clear();
            _formReady = false;
            _formFor = Id;
            Dispatcher.Dispatch(new OpenEditor(Id));
        }
    }

    private void UploadMedia(StageLineForm stage, StageMediaUpload upload)
    {
        if (stage.LineId is { } stageId)
        {
            Dispatcher.Dispatch(new UploadStageMedia(stageId, upload));
        }
        else
        {
            stage.PendingMedia.Add(upload);
            _dirty = true;
        }
    }

    private void RemoveMedia(StageLineForm stage, Guid mediaId)
    {
        if (stage.LineId is { } stageId)
        {
            Dispatcher.Dispatch(new RemoveStageMedia(stageId, mediaId));
        }
    }

    /// <summary>Builds the form once, when the data for this route has arrived.</summary>
    protected override void OnAfterRender(bool firstRender)
    {
        if (_formReady || State.Value.RecipeId != Id || State.Value.Data is not Loadable<EditorData>.Loaded { Data: var data })
        {
            return;
        }

        _form = data.Recipe is { } recipe ? RecipeForm.From(recipe) : RecipeForm.New(data.StageTypes);
        _context = new EditContext(_form);
        _context.OnFieldChanged += (_, _) =>
        {
            _dirty = true;
            StateHasChanged();
        };
        if (data.Recipe is { } loaded)
        {
            Dispatcher.Dispatch(new LoadRecipePhoto(loaded.Id, loaded.HasPhoto));
            foreach (var stage in loaded.Stages)
            {
                Dispatcher.Dispatch(new StageMediaKnown(stage.LineId, stage.Media));
            }

            Dispatcher.Dispatch(new LoadStagePhotos([.. loaded.Stages.SelectMany(s => s.Media)]));
        }

        // Lines whose ingredient is not on the loaded catalog page (e.g. beyond the first 100) stay selectable.
        var missing = (data.Recipe?.Ingredients ?? [])
            .Where(line => data.Ingredients.All(i => i.Id != line.IngredientId))
            .DistinctBy(line => line.IngredientId)
            .Select(line => new SelectOption(line.IngredientId.ToString(), $"{line.IngredientName} ({L.Unit(line.UnitCode)})"));
        _ingredientOptions = [.. data.Ingredients.Select(i => new SelectOption(i.Id.ToString(), $"{i.Name} ({L.Unit(i.UnitCode)})"))
            .Concat(missing).OrderBy(o => o.Text, StringComparer.CurrentCultureIgnoreCase)];
        _stageTypeOptions = [.. data.StageTypes.Select(t => new SelectOption(t.Code, L.T(t.Name)))];
        _formReady = true;
        StateHasChanged();
    }

    private void Move<T>(List<T> list, int index, int offset)
    {
        var target = index + offset;
        if (target < 0 || target >= list.Count)
        {
            return;
        }

        (list[index], list[target]) = (list[target], list[index]);
        _dirty = true;
    }

    private void Add<T>(List<T> list, T line) => Insert(list, list.Count, line);

    private void Insert<T>(List<T> list, int index, T line)
    {
        list.Insert(index, line);
        _dirty = true;
    }

    private void Remove<T>(List<T> list, T line)
    {
        list.Remove(line);
        _dirty = true;
    }

    private void Reorder<T>(List<T>? list, int from, int to)
    {
        if (list is null || from == to || from < 0 || to < 0 || from >= list.Count || to >= list.Count)
        {
            return;
        }

        var line = list[from];
        list.RemoveAt(from);
        list.Insert(to, line);
        _dirty = true;
        StateHasChanged();
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);
        if (_reorderAttached || _form is null || _context is null || State.Value.Data is not Loadable<EditorData>.Loaded)
        {
            return;
        }

        _reorderAttached = true;
        try
        {
            _reorder ??= await JS.InvokeAsync<IJSObjectReference>("import", "./_content/OneLoaf.Web.Features.Recipes/reorder.js");
            _self ??= DotNetObjectReference.Create(this);
            await _reorder.InvokeVoidAsync("attach", _ingredientList, _self, nameof(ReorderIngredients));
            await _reorder.InvokeVoidAsync("attach", _stageList, _self, nameof(ReorderStages));
        }
        catch (JSException)
        {
            // Dragging is an extra: the menu of every row still moves it.
        }
    }

    /// <inheritdoc />
    protected override async ValueTask DisposeAsyncCore(bool disposing)
    {
        _self?.Dispose();
        if (_reorder is not null)
        {
            try
            {
                await _reorder.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
                // The page is gone with the circuit.
            }
        }

        await base.DisposeAsyncCore(disposing);
    }

    private void SetTitle(string? title)
    {
        if (_form is null || _context is null)
        {
            return;
        }

        _form.Title = title;
        _context.NotifyFieldChanged(new FieldIdentifier(_form, nameof(RecipeForm.Title)));
    }

    private void SetYield(int loaves)
    {
        if (_form is null || _context is null)
        {
            return;
        }

        _form.YieldLoaves = loaves;
        _context.NotifyFieldChanged(new FieldIdentifier(_form, nameof(RecipeForm.YieldLoaves)));
    }

    private void SetArchived(Guid id, bool archived)
    {
        _leaving = true;
        Dispatcher.Dispatch(new SetRecipeArchived(id, archived));
    }

    private void GuardLeave(LocationChangingContext context)
    {
        if (_dirty && !_leaving)
        {
            context.PreventNavigation();
            _leaveTo = context.TargetLocation;
            StateHasChanged();
        }
    }

    private void Leave()
    {
        if (_leaveTo is { } target)
        {
            _leaving = true;
            _leaveTo = null;
            Navigation.NavigateTo(target);
        }
    }

    private void Save()
    {
        if (State.Value.Busy || _form is null)
        {
            return;
        }

        _issues = [];
        _issuesReference = null;
        _saveError = null;
        _leaving = true;
        Dispatcher.Dispatch(new SaveRecipe(Id, _form.ToRequest())
        {
            Media = [.. _form.Stages.SelectMany((stage, i) => stage.PendingMedia.Select(upload => new PendingStageMedia(i + 1, upload)))],
        });
    }

    /// <summary>Lists every field that blocks the save and opens the stages among them.</summary>
    private void ShowIssues()
    {
        _saveError = null;
        _issues = [];
        if (_form is null || _context is null)
        {
            return;
        }

        foreach (var message in Messages(_form, [nameof(RecipeForm.Title)]))
        {
            _issues.Add(new Issue($"{L.T("Title")}: {message}", FocusTitle));
        }

        foreach (var message in Messages(_form, [nameof(RecipeForm.YieldLoaves), nameof(RecipeForm.LoafWeightG), nameof(RecipeForm.Notes), nameof(RecipeForm.Ingredients)]))
        {
            _issues.Add(new Issue(message, null));
        }

        foreach (var line in _form.Ingredients)
        {
            foreach (var message in Messages(line, IngredientFields))
            {
                var row = _ingredientRows.GetValueOrDefault(line);
                _issues.Add(new Issue($"{row?.Name ?? L.T("Ingredient")}: {message}", row is null ? null : () => row.FocusAsync().AsTask()));
            }
        }

        for (var i = 0; i < _form.Stages.Count; i++)
        {
            var stage = _form.Stages[i];
            foreach (var message in Messages(stage, StageFields))
            {
                stage.Expanded = true;
                var row = _stageRows.GetValueOrDefault(stage);
                var name = string.IsNullOrWhiteSpace(stage.Name) ? L.T("Stage {0}", i + 1) : stage.Name;
                _issues.Add(new Issue($"{name}: {message}", row is null ? null : () => row.FocusAsync().AsTask()));
            }
        }
    }

    private IEnumerable<string> Messages(object model, string[] fields) =>
        fields.Select(field => string.Join(" ", _context!.GetValidationMessages(new FieldIdentifier(model, field)))).Where(text => text.Length > 0);

    private async Task FocusTitle()
    {
        await _pageTitle.FocusAsync();
        await _barTitle.FocusAsync();
    }

    private void ShowServerError(ApiError error)
    {
        _leaving = false;
        if (error.Kind == ApiErrorKind.Validation && _server is not null)
        {
            var unmatched = _server.Display(error.FieldErrors);
            ShowIssues();
            _issues.AddRange(unmatched.Select(message => new Issue(message, null)));
            _issuesReference = error.CorrelationId;
            if (_issues.Count == 0)
            {
                _saveError = error;
            }
        }
        else
        {
            _issues = [];
            _saveError = error;
        }

        StateHasChanged();
    }

    private void Delete()
    {
        if (Id is { } id)
        {
            _leaving = true;
            Dispatcher.Dispatch(new DeleteRecipe(id));
        }

        _confirmDelete = false;
    }

    private sealed record Issue(string Text, Func<Task>? Focus);
}

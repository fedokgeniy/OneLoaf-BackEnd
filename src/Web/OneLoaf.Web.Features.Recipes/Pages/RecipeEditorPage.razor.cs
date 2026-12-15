using Fluxor;
using Microsoft.AspNetCore.Components;
using OneLoaf.Web.Features.Recipes.Models;
using OneLoaf.Web.Features.Recipes.State;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Forms;
using OneLoaf.Web.Shared.State;
using OneLoaf.Web.Shared.State.Media;
using OneLoaf.Web.Shared.State.Photos;
using OneLoaf.Web.Shared.Ui;

namespace OneLoaf.Web.Features.Recipes.Pages;

/// <summary>
/// <c>/recipes/new</c>, <c>/recipes/{id}/edit</c> (US-05, US-09, US-10): general data, ingredient lines and stages as
/// editable lists with Move up / Move down / Remove; client validation of every row, server errors mapped to the row
/// field (<c>stages[0].maxDurationMinutes</c>). Archive, restore and delete for an existing recipe.
/// </summary>
public sealed partial class RecipeEditorPage
{
    private RecipeForm? _form;
    private Guid? _formFor;
    private bool _formReady;
    private ServerValidation? _server;
    private string? _summary;
    private string? _summaryReference;
    private bool _confirmDelete;
    private IReadOnlyList<SelectOption> _ingredientOptions = [];
    private IReadOnlyList<SelectOption> _stageTypeOptions = [];
    private IngredientForm? _newIngredient;
    private ServerValidation? _newIngredientServer;
    private ApiError? _newIngredientError;
    private bool _creatingIngredient;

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

    /// <summary>Recipe id; null for a new recipe.</summary>
    [Parameter]
    public Guid? Id { get; set; }

    private string PageTitle => Id is null
        ? L.T("New recipe")
        : State.Value.Data.Value?.Recipe is { } recipe ? L.T("Edit recipe · {0}", recipe.Title) : L.T("Edit recipe");

    private string BackHref => Id is { } id ? $"recipes/{id}" : "recipes";

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        base.OnInitialized();
        SubscribeToAction<RecipeSaveFailed>(a => ShowServerError(a.Error));
        SubscribeToAction<EditorIngredientCreated>(OnIngredientCreated);
        SubscribeToAction<EditorIngredientFailed>(OnIngredientFailed);
    }

    private IReadOnlyList<SelectOption> CategoryOptions =>
        State.Value.Data.Value?.Categories?.Select(c => new SelectOption(c.Code, L.T(c.Name))).ToList() ?? [];

    private IReadOnlyList<SelectOption> UnitOptions =>
        State.Value.Data.Value?.Units?.Select(u => new SelectOption(u.Code, $"{L.T(u.Name)} ({L.Unit(u.Code)})")).ToList() ?? [];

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
        Dispatcher.Dispatch(new CreateEditorIngredient(_newIngredient.ToRequest(isFlour: false)));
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
        StateHasChanged();
    }

    private void OnIngredientFailed(EditorIngredientFailed failed)
    {
        _creatingIngredient = false;
        var error = failed.Error;
        if (error.Kind == ApiErrorKind.Validation && _newIngredientServer is not null && _newIngredientServer.Display(error.FieldErrors).Count == 0)
        {
            StateHasChanged();
            return;
        }

        if (error.Kind == ApiErrorKind.Conflict && _newIngredientServer is not null)
        {
            _newIngredientServer.DisplayFor(nameof(IngredientForm.Name), error.Message);
        }
        else
        {
            _newIngredientError = error;
        }

        StateHasChanged();
    }

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        if (!_formReady || _formFor != Id)
        {
            _form = null;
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

    private static void Move<T>(List<T> list, int index, int offset)
    {
        var target = index + offset;
        if (target < 0 || target >= list.Count)
        {
            return;
        }

        (list[index], list[target]) = (list[target], list[index]);
    }

    private void Save()
    {
        if (State.Value.Busy || _form is null)
        {
            return;
        }

        _summary = null;
        _summaryReference = null;
        Dispatcher.Dispatch(new SaveRecipe(Id, _form.ToRequest())
        {
            Media = [.. _form.Stages.SelectMany((stage, i) => stage.PendingMedia.Select(upload => new PendingStageMedia(i + 1, upload)))],
        });
    }

    private void ShowSummary() =>
        _summary = L.T("Check the highlighted fields; nothing was saved yet.");

    private void ShowServerError(ApiError error)
    {
        _summaryReference = error.CorrelationId;
        if (error.Kind == ApiErrorKind.Validation && _server is not null)
        {
            var unmatched = _server.Display(error.FieldErrors);
            _summary = unmatched.Count > 0 ? string.Join(" ", unmatched) : L.T("Check the highlighted fields.");
        }
        else
        {
            _summary = error.Message;
        }

        StateHasChanged();
    }

    private void Delete()
    {
        if (Id is { } id)
        {
            Dispatcher.Dispatch(new DeleteRecipe(id));
        }

        _confirmDelete = false;
    }
}

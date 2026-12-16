using System.Globalization;
using Fluxor;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using OneLoaf.Web.Features.Production.Models;
using OneLoaf.Web.Features.Production.State;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.Shared.Formatting;
using OneLoaf.Web.Shared.Forms;
using OneLoaf.Web.Shared.State;
using OneLoaf.Web.Shared.Ui;

namespace OneLoaf.Web.Features.Production.Pages;

/// <summary>
/// <c>/batches/new</c> (US-20, US-29, US-52) in three steps: the recipes with their loaves, the start or ready-by time
/// with the starters, and the check of the plan before saving. The preview (start, ready window, cost, stock, stages)
/// comes from <c>POST /batches/preview</c> after every change.
/// </summary>
public sealed partial class NewBatchPage
{
    private static string InvalidText => L.T("Check the highlighted fields; the batch is not saved yet.");

    private static readonly IReadOnlyList<SegmentOption<PlanMode>> ModeOptions =
        [new(PlanMode.StartAt, L.T("Start time")), new(PlanMode.ReadyBy, L.T("Ready by"))];

    private readonly BatchForm _form = new();
    private EditContext? _editContext;
    private ServerValidation? _server;
    private string? _summary;
    private string? _summaryReference;
    private bool _checking;
    private bool _showPlan;
    private BatchItemForm? _draft;
    private int? _draftIndex;
    private string? _draftError;
    private BatchDto? _planSource;
    private IReadOnlyList<BatchItemDto> _plan = [];

    [Inject]
    private IState<NewBatchState> State { get; set; } = default!;

    [Inject]
    private IDispatcher Dispatcher { get; set; } = default!;

    [Inject]
    private TimeProvider Time { get; set; } = default!;

    /// <summary>Recipe to start with (from "Plan a batch" on a recipe).</summary>
    [SupplyParameterFromQuery(Name = "recipeId")]
    public Guid? RecipeId { get; set; }

    private bool NameInvalid => _editContext?.GetValidationMessages(new FieldIdentifier(_form, nameof(BatchForm.Name))).Any() == true;

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        base.OnInitialized();
        var start = Time.GetLocalNow().AddHours(1);
        _form.Date = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _form.Time = start.ToString("HH:00", CultureInfo.InvariantCulture);
        if (RecipeId is { } recipe)
        {
            _form.Items.Add(new BatchItemForm { RecipeId = recipe.ToString() });
        }

        _editContext = new EditContext(_form);
        _editContext.OnFieldChanged += (_, e) =>
        {
            _summary = null;
            if (e.FieldIdentifier.FieldName is not (nameof(BatchForm.Name) or nameof(BatchForm.Notes)))
            {
                SchedulePreview();
            }
        };
        SubscribeToAction<NewBatchDataLoaded>(_ => SchedulePreview());
        SubscribeToAction<BatchCreateFailed>(a => ShowError(a.Error));
        Dispatcher.Dispatch(new OpenNewBatch());
    }

    private static string StepClass(int number, int current) =>
        number < current ? "nb__no--done" : number == current ? "nb__no--current" : "nb__no--idle";

    private static IReadOnlyList<SelectOption> RecipeOptions(NewBatchData data) =>
        [.. data.Recipes.Where(r => !r.IsArchived).Select(r => new SelectOption(r.Id.ToString(), r.Title))];

    private static IReadOnlyList<SelectOption> StarterOptions(NewBatchData data) =>
        [.. data.Starters.Where(s => s.IsActive).Select(s => new SelectOption(s.Id.ToString(), s.Name))];

    /// <summary>
    /// When the reminder comes: a fed starter needs its time to peak, so the API sends the reminder that long before
    /// kneading. The time is the starter's own setting; it is only shown here.
    /// </summary>
    private static string ReminderHelp(NewBatchData data, BatchItemForm item) =>
        data.Starters.FirstOrDefault(s => s.Id.ToString() == item.StarterId)?.RiseHours is { } hours
            ? L.T("A fed starter needs time to ripen: the reminder comes {0} h before kneading, the time to peak of this starter.", DisplayFormat.Number(hours, 1))
            : L.T("Set the time to peak of this starter to get the reminder.");

    private static string RecipeTitle(NewBatchData data, BatchItemForm item) =>
        data.Recipes.FirstOrDefault(r => r.Id.ToString() == item.RecipeId)?.Title ?? L.T("recipe");

    private static string PlanSummary(BatchDto batch)
    {
        var stages = L.N(batch.Items.Sum(i => i.Stages.Count), "{0} stage", "{0} stages");
        return batch.PlannedReadyTo is { } end
            ? L.T("{0}, {1} to {2}", stages, DisplayFormat.DayTime(batch.PlannedStartAt), DisplayFormat.DayTime(end))
            : stages;
    }

    private string WhenSummary(NewBatchData data)
    {
        var moment = _form.Moment() is { } at ? DisplayFormat.DayTime(at) : "—";
        var when = _form.Mode == PlanMode.ReadyBy ? L.T("Ready by {0}.", moment) : L.T("Start {0}.", moment);
        var starters = _form.Items
            .Select(i => data.Starters.FirstOrDefault(s => s.Id.ToString() == i.StarterId)?.Name)
            .Where(n => n is not null).Distinct().ToList();
        return starters.Count == 0 ? $"{when} {L.T("No starter.")}" : $"{when} {L.T("Starters: {0}.", string.Join(", ", starters))}";
    }

    /// <summary>
    /// The recipes of a preview for the plan. A preview is not saved, so its recipes and stages all carry the empty id;
    /// the plan tells rows and lanes apart by id, so each gets one here.
    /// </summary>
    private IReadOnlyList<BatchItemDto> PlanItems(BatchDto batch)
    {
        if (!ReferenceEquals(batch, _planSource))
        {
            _planSource = batch;
            _plan = [.. batch.Items.Select(i => i with { Id = Guid.NewGuid(), Stages = [.. i.Stages.Select(s => s with { Id = Guid.NewGuid() })] })];
        }

        return _plan;
    }

    private void SetName(string? name)
    {
        _form.Name = name;
        _editContext?.NotifyFieldChanged(new FieldIdentifier(_form, nameof(BatchForm.Name)));
    }

    private void SetMode(PlanMode mode)
    {
        _form.Mode = mode;
        SchedulePreview();
    }

    private void NewItem()
    {
        _draftIndex = null;
        _draftError = null;
        _draft = new BatchItemForm();
    }

    private void EditItem(int index)
    {
        var item = _form.Items[index];
        _draftIndex = index;
        _draftError = null;
        _draft = new BatchItemForm { RecipeId = item.RecipeId, Loaves = item.Loaves, StarterId = item.StarterId, Remind = item.Remind };
    }

    private void CloseItem() => _draft = null;

    private void ApplyItem()
    {
        if (_draft is null)
        {
            return;
        }

        if (!_draft.IsComplete)
        {
            _draftError = L.T("Choose a recipe.");
            return;
        }

        if (_draftIndex is { } index)
        {
            var item = _form.Items[index];
            item.RecipeId = _draft.RecipeId;
            item.Loaves = _draft.Loaves;
        }
        else
        {
            _form.Items.Add(_draft);
        }

        _draft = null;
        ItemsChanged();
    }

    private void RemoveItem()
    {
        if (_draftIndex is { } index)
        {
            _form.Items.RemoveAt(index);
        }

        _draft = null;
        ItemsChanged();
    }

    private void ItemsChanged()
    {
        _form.IngredientScale = null;
        _checking = _checking && _form.Items.Count > 0;
        SchedulePreview();
    }

    /// <summary>Offer of the stock check: the loaves the stock covers (one-item batches).</summary>
    private void UseLoaves(int loaves)
    {
        if (_form.Items.Count == 1)
        {
            _form.Items[0].Loaves = loaves;
            _form.IngredientScale = null;
            SchedulePreview();
        }
    }

    /// <summary>Offer of the stock check: the same loaves from the share of the dough the stock covers.</summary>
    private void UseScale(decimal scale)
    {
        _form.IngredientScale = scale;
        SchedulePreview();
    }

    private void UseFullRecipe()
    {
        _form.IngredientScale = null;
        SchedulePreview();
    }

    /// <summary>Asks for a preview when the form is complete enough; otherwise clears it.</summary>
    private void SchedulePreview()
    {
        if (!_form.CanPreview || _form.Moment() is not { } moment)
        {
            Dispatcher.Dispatch(new ClearPreview());
            return;
        }

        var readyAt = _form.Mode == PlanMode.ReadyBy ? moment : (DateTimeOffset?)null;
        Dispatcher.Dispatch(new PreviewBatch(Guid.NewGuid(), _form.ToRequest(moment), readyAt));
    }

    private void Check()
    {
        if (_editContext?.Validate() != true)
        {
            ShowInvalid();
            return;
        }

        _summaryReference = null;
        _summary = _form.CanPreview ? null : L.T("Add a recipe and set the time first.");
        _checking = _form.CanPreview;
    }

    private void ShowInvalid()
    {
        _summaryReference = null;
        _summary = InvalidText;
    }

    private void Save()
    {
        if (!_checking)
        {
            Check();
            return;
        }

        if (State.Value.Saving || _form.Moment() is not { } moment)
        {
            return;
        }

        _summary = null;
        var start = moment;
        if (_form.Mode == PlanMode.ReadyBy)
        {
            if (State.Value.Preview is not Loadable<BatchPreview>.Loaded { Data: var preview })
            {
                if (State.Value.Preview is Loadable<BatchPreview>.Failed)
                {
                    _summary = L.T("The plan could not be calculated. Check the recipes and the time, then save again.");
                    SchedulePreview();
                }
                else
                {
                    _summary = L.T("Wait for the preview: the start time is planned from the ready-by time.");
                }

                return;
            }

            start = preview.Batch.PlannedStartAt;
        }

        Dispatcher.Dispatch(new CreateBatch(_form.ToRequest(start)));
    }

    private void ShowError(ApiError error)
    {
        _summaryReference = error.CorrelationId;
        _summary = error.Kind == ApiErrorKind.Validation && _server is not null
            ? _server.Display(error.FieldErrors) is { Count: > 0 } unmatched ? string.Join(" ", unmatched) : InvalidText
            : error.Message;
        StateHasChanged();
    }
}

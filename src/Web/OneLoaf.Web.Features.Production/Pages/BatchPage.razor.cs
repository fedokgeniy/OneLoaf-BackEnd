using System.Globalization;
using Fluxor;
using Microsoft.AspNetCore.Components;
using OneLoaf.Web.Features.Production.Components;
using OneLoaf.Web.Features.Production.State;
using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.Shared.State;
using OneLoaf.Web.Shared.Ui;

namespace OneLoaf.Web.Features.Production.Pages;

/// <summary>
/// <c>/batches/{id}</c> (US-21–25, US-31): progress, the current stage with its countdown and actions, figures per
/// recipe, the kneading plan explanation, all stages, and the batch actions (cancel, delete, save as variant). A
/// started batch follows the clock: the API ends a stage when its time is over and starts the next one, so the page
/// shows the time left and asks the API again when a stage should have ended. Cancel and delete ask whether the
/// ingredients were used, so the stock is right afterwards.
/// </summary>
public sealed partial class BatchPage
{
    /// <summary>How often the page asks the API again while it waits for a stage that should have ended.</summary>
    private static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(5);

    private static readonly IReadOnlyList<SegmentOption<StageView>> ViewOptions =
        [new(StageView.ByRecipe, "By recipe"), new(StageView.ByTime, "By time")];

    private const int NextCount = 4;

    private readonly CancellationTokenSource _leaving = new();
    private StageView? _view;
    private DateTimeOffset _now;
    private DateTimeOffset _refreshedAt;
    private bool _confirmCancel;
    private bool _confirmDelete;
    private bool _ingredientsUsed;
    private string? _variantTitle;

    [Inject]
    private IState<BatchState> State { get; set; } = default!;

    [Inject]
    private IDispatcher Dispatcher { get; set; } = default!;

    [Inject]
    private NavigationManager Navigation { get; set; } = default!;

    [Inject]
    private TimeProvider Time { get; set; } = default!;

    /// <summary>Batch id.</summary>
    [Parameter]
    public Guid Id { get; set; }

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        base.OnInitialized();
        _now = Time.GetUtcNow();
        SubscribeToAction<BatchDeleted>(deleted =>
        {
            if (deleted.Id == Id)
            {
                Navigation.NavigateTo("batches");
            }
        });
        _ = TickAsync(_leaving.Token);
    }

    /// <inheritdoc />
    protected override async ValueTask DisposeAsyncCore(bool disposing)
    {
        if (disposing)
        {
            await _leaving.CancelAsync();
            _leaving.Dispose();
        }

        await base.DisposeAsyncCore(disposing);
    }

    /// <summary>
    /// Every second while a stage runs: the countdown moves on, and when a stage should have ended the batch is asked
    /// for again until the API has moved it on.
    /// </summary>
    private async Task TickAsync(CancellationToken leaving)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), Time);
            while (await timer.WaitForNextTickAsync(leaving))
            {
                if (State.Value.Batch.Value is not { Status: BatchStatuses.InProgress } batch || batch.Id != Id)
                {
                    continue;
                }

                _now = Time.GetUtcNow();
                var overdue = AllStages(batch).Any(s => s.Status == StageStatuses.Running && s.PlannedEndMaxAt <= _now);
                if (overdue && State.Value.BusyStageId is null && _now - _refreshedAt >= RefreshEvery)
                {
                    _refreshedAt = _now;
                    Dispatcher.Dispatch(new OpenBatch(Id));
                }

                await InvokeAsync(StateHasChanged);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        if (State.Value.BatchId != Id || State.Value.Batch is Shared.State.Loadable<BatchDto>.NotAsked)
        {
            Dispatcher.Dispatch(new OpenBatch(Id));
        }
    }

    /// <summary>Stages of all items in batch order.</summary>
    private static List<BatchStageDto> AllStages(BatchDto batch) =>
        [.. batch.Items.OrderBy(i => i.SortOrder).SelectMany(i => i.Stages.OrderBy(s => s.SortOrder))];

    private void LoadIngredients(BatchDto batch)
    {
        if (State.Value.Ingredients is Loadable<BatchIngredientsDto>.NotAsked or Loadable<BatchIngredientsDto>.Failed)
        {
            Dispatcher.Dispatch(new LoadBatchIngredients(batch.Id));
        }
    }

    /// <summary>
    /// Number of every stage in the chosen order: inside its recipe, or in one list by the planned start when a
    /// batch of several recipes is shown by time.
    /// </summary>
    private static Dictionary<Guid, int> Numbers(BatchDto batch, bool byTime) => byTime
        ? AllStages(batch).Select((stage, index) => (stage, index)).OrderBy(p => p.stage.PlannedStartAt).ThenBy(p => p.index)
            .Select((p, index) => (p.stage.Id, Number: index + 1)).ToDictionary(p => p.Id, p => p.Number)
        : batch.Items.SelectMany(i => i.Stages.OrderBy(s => s.SortOrder).Select((s, index) => (s.Id, Number: index + 1)))
            .ToDictionary(p => p.Id, p => p.Number);

    /// <summary>What comes after the current stages: the next stages and the moments to switch an oven on.</summary>
    private static List<NextStep> NextSteps(BatchDto batch, List<BatchStageDto> current, bool several)
    {
        var steps = new List<NextStep>();
        foreach (var item in batch.Items)
        {
            foreach (var stage in item.Stages.Where(s => s.Status == StageStatuses.Pending))
            {
                if (!current.Contains(stage))
                {
                    string?[] who = [several ? item.RecipeTitle : null, StageText.Equipment(stage)];
                    var text = string.Join(" · ", who.Where(w => w is not null));
                    steps.Add(new NextStep(stage.PlannedStartAt, StageText.Name(stage), text.Length == 0 ? null : text));
                }

                if (stage.PreheatStartAt is { } preheat)
                {
                    steps.Add(new NextStep(preheat, "Heat the oven", $"{stage.EquipmentName ?? "Oven"}, for {StageText.Name(stage)}"));
                }
            }
        }

        return [.. steps.OrderBy(s => s.At).Take(NextCount)];
    }

    /// <summary>The running stages (one per recipe of the batch), else the first pending one, else none.</summary>
    private static List<BatchStageDto> CurrentStages(List<BatchStageDto> stages)
    {
        var running = stages.Where(s => s.Status == StageStatuses.Running).ToList();
        return running.Count > 0 ? running : [.. stages.Where(s => s.Status == StageStatuses.Pending).Take(1)];
    }

    private static int Finished(List<BatchStageDto> stages) =>
        stages.Count(s => s.Status is StageStatuses.Done or StageStatuses.Skipped);

    private static string ProgressWidth(List<BatchStageDto> stages) =>
        stages.Count == 0 ? "0%" : string.Create(CultureInfo.InvariantCulture, $"{Finished(stages) * 100 / stages.Count}%");

    private static string StatusBadge(string status) => status switch
    {
        BatchStatuses.InProgress => "ol-badge--running",
        BatchStatuses.Done => "ol-badge--done",
        BatchStatuses.Cancelled => "ol-badge--neutral",
        _ => "ol-badge--planned",
    };

    private static string StatusText(string status) => status switch
    {
        BatchStatuses.InProgress => "In progress",
        BatchStatuses.Done => "Done",
        BatchStatuses.Cancelled => "Cancelled",
        _ => "Planned",
    };

    private void Run(BatchDto batch, BatchStageDto stage, StageCommandKind kind)
    {
        if (State.Value.BusyStageId is null)
        {
            Dispatcher.Dispatch(new RunStageCommand(batch.Id, stage.Id, kind));
        }
    }

    /// <summary>
    /// More time for a running stage is an extension (US-24): the API moves its end and what follows. A stage that has
    /// not started gets new planned durations for this batch (US-21), both moved by the chosen minutes.
    /// </summary>
    private void Adjust(BatchDto batch, StageAdjustment adjustment)
    {
        if (State.Value.BusyStageId is not null)
        {
            return;
        }

        var (stage, minutes) = adjustment;
        Dispatcher.Dispatch(stage.Status == StageStatuses.Running && minutes > 0
            ? new RunStageCommand(batch.Id, stage.Id, StageCommandKind.Extend, Minutes: minutes)
            : new RunStageCommand(batch.Id, stage.Id, StageCommandKind.Adjust,
                new StageDurationRequest(Math.Max(0, stage.PlannedMinMinutes + minutes), Math.Max(0, stage.PlannedMaxMinutes + minutes))));
    }

    private string StockHint => _ingredientsUsed
        ? "What the batch took from the stock stays taken."
        : "What the batch took from the stock is returned.";

    private void CancelBatch(BatchDto batch)
    {
        _confirmCancel = false;
        Dispatcher.Dispatch(new CancelBatch(batch.Id, _ingredientsUsed));
    }

    /// <summary>A batch that has started has usually used its ingredients; a planned one has not.</summary>
    private void AskCancel(BatchDto batch)
    {
        _ingredientsUsed = batch.Status == BatchStatuses.InProgress;
        _confirmCancel = true;
    }

    /// <summary>A planned or cancelled batch has usually not touched the shelf; a baked one has.</summary>
    private void AskDelete(BatchDto batch)
    {
        _ingredientsUsed = batch.Status == BatchStatuses.Done;
        _confirmDelete = true;
    }

    private void DeleteBatch(BatchDto batch)
    {
        _confirmDelete = false;
        Dispatcher.Dispatch(new DeleteBatch(batch.Id, _ingredientsUsed));
    }

    private void SaveVariant(BatchDto batch)
    {
        var title = string.IsNullOrWhiteSpace(_variantTitle) ? null : _variantTitle.Trim();
        _variantTitle = null;
        Dispatcher.Dispatch(new SaveBatchAsVariant(batch.Id, batch.Items.OrderBy(i => i.SortOrder).FirstOrDefault()?.Id, title));
    }

    private sealed record NextStep(DateTimeOffset At, string Name, string? Who);

    private enum StageView
    {
        ByRecipe,
        ByTime,
    }
}

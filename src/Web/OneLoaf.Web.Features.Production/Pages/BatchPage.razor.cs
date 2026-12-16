using Fluxor;
using Microsoft.AspNetCore.Components;
using OneLoaf.Web.Features.Production.Components;
using OneLoaf.Web.Features.Production.State;
using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.Shared.Formatting;
using OneLoaf.Web.Shared.State;
using OneLoaf.Web.Shared.State.Media;
using OneLoaf.Web.Shared.State.Photos;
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
        [new(StageView.ByRecipe, L.T("By recipe")), new(StageView.ByTime, L.T("By time"))];

    private readonly CancellationTokenSource _leaving = new();
    private StageView? _view;
    private DateTimeOffset _now;
    private DateTimeOffset _refreshedAt;
    private bool _showMedia;
    private bool _focusSide;
    private Guid? _mediaStageId;
    private Guid? _mediaId;
    private Guid? _shownVideoId;
    private Guid? _linkAskedFor;
    private DateTimeOffset _linkAskedAt;
    private Guid _shownBatchId;
    private ElementReference _side;
    private bool _confirmCancel;
    private bool _confirmDelete;
    private bool _ingredientsUsed;
    private string? _variantTitle;

    [Inject]
    private IState<BatchState> State { get; set; } = default!;

    [Inject]
    private IDispatcher Dispatcher { get; set; } = default!;

    [Inject]
    private IState<StageMediaState> Media { get; set; } = default!;

    [Inject]
    private IState<PhotosState> Photos { get; set; } = default!;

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
                _now = Time.GetUtcNow();
                if (State.Value.Batch.Value is not { Status: BatchStatuses.InProgress } batch || batch.Id != Id)
                {
                    if (_shownVideoId is not null)
                    {
                        await InvokeAsync(StateHasChanged);
                    }

                    continue;
                }

                var overdue = batch.PausedAt is null && AllStages(batch).Any(s => s.Status == StageStatuses.Running && s.PlannedEndMaxAt <= _now);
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
        if (_shownBatchId != Id)
        {
            _shownBatchId = Id;
            _view = null;
            _showMedia = false;
            _mediaStageId = null;
            _mediaId = null;
            _refreshedAt = default;
        }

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
    /// The stage whose media the viewer shows. While stages are current it is one of them: the chosen one, else the first
    /// with media, else the first, so a finished stage gives way to the next. A batch without current stages shows the
    /// first stage with media.
    /// </summary>
    private BatchStageDto? MediaStage(List<BatchStageDto> stages, List<BatchStageDto> current) =>
        current.FirstOrDefault(s => s.Id == _mediaStageId)
        ?? current.FirstOrDefault(s => s.Media.Count > 0)
        ?? current.FirstOrDefault()
        ?? stages.FirstOrDefault(s => s.Media.Count > 0);

    private void UploadMedia(BatchStageDto? stage, StageMediaUpload upload)
    {
        if (stage?.RecipeStageId is { } recipeStageId)
        {
            Dispatcher.Dispatch(new UploadStageMedia(recipeStageId, upload));
        }
    }

    /// <summary>Shows a photo or video in the right column.</summary>
    private void OpenMedia(BatchStageDto? stage, StageMediaDto? item)
    {
        _focusSide = !_showMedia;
        _showMedia = true;
        _mediaStageId = stage?.Id;
        _mediaId = item?.Id;
    }

    private void RetryMedia(StageMediaDto item)
    {
        if (item.IsVideo)
        {
            Dispatcher.Dispatch(new OpenStageVideo(item.Id));
        }
        else
        {
            Dispatcher.Dispatch(new LoadStagePhotos([item]));
        }
    }

    /// <summary>
    /// The player of the video on screen needs a link: it is asked for when the video is shown, whether the baker chose
    /// it or the viewer moved on to it, and again when the link has expired. A failed request waits for "Try again".
    /// </summary>
    private void AskForVideoLink()
    {
        var now = Time.GetUtcNow();
        if (_shownVideoId is not { } id || Media.Value.LinkFor(id, now) is not null || Media.Value.Failed.Contains(id)
            || (_linkAskedFor == id && now - _linkAskedAt < RefreshEvery))
        {
            return;
        }

        _linkAskedFor = id;
        _linkAskedAt = now;
        Dispatcher.Dispatch(new OpenStageVideo(id));
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);
        AskForVideoLink();
        if (_focusSide)
        {
            // On a phone the viewer is below the cards: focus brings it into view.
            _focusSide = false;
            await _side.FocusAsync();
        }
    }

    /// <summary>The running stages (one per recipe of the batch), else the first pending one, else none.</summary>
    private static List<BatchStageDto> CurrentStages(List<BatchStageDto> stages)
    {
        var running = stages.Where(s => s.Status == StageStatuses.Running).ToList();
        return running.Count > 0 ? running : [.. stages.Where(s => s.Status == StageStatuses.Pending).Take(1)];
    }

    private static int Finished(List<BatchStageDto> stages) =>
        stages.Count(s => s.Status is StageStatuses.Done or StageStatuses.Skipped);

    private static List<string> Facts(BatchDto batch, List<BatchStageDto> stages)
    {
        List<string> facts = [DisplayFormat.Loaves(batch.Items.Sum(i => i.Loaves))];
        if (batch.PlannedReadyFrom is { } from && batch.PlannedReadyTo is { } to)
        {
            facts.Add(L.T("Ready {0}", DisplayFormat.TimeWindow(from, to, batch.PlannedStartAt)));
        }

        facts.Add(L.T("{0} of {1} stages done", Finished(stages), stages.Count));
        return facts;
    }

    private static string StatusBadge(BatchDto batch) => batch.PausedAt is not null ? "ol-badge--neutral" : StatusBadge(batch.Status);

    private static string StatusText(BatchDto batch) => batch.PausedAt is not null ? L.T("Paused") : StatusText(batch.Status);

    private void SetPaused(BatchDto batch, bool paused)
    {
        if (!State.Value.BusyBatch)
        {
            Dispatcher.Dispatch(new SetBatchPaused(batch.Id, paused));
        }
    }

    private void RunComment(BatchDto batch, CommentCommandKind kind, Guid? commentId = null, string? text = null)
    {
        if (!State.Value.BusyComment)
        {
            Dispatcher.Dispatch(new RunCommentCommand(batch.Id, kind, commentId, text));
        }
    }

    private static string StatusBadge(string status) => status switch
    {
        BatchStatuses.InProgress => "ol-badge--running",
        BatchStatuses.Done => "ol-badge--done",
        BatchStatuses.Cancelled => "ol-badge--neutral",
        _ => "ol-badge--planned",
    };

    private static string StatusText(string status) => status switch
    {
        BatchStatuses.InProgress => L.T("Running"),
        BatchStatuses.Done => L.C("Done", "batch"),
        BatchStatuses.Cancelled => L.T("Cancelled"),
        _ => L.T("Planned"),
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
        ? L.T("What the batch took from the stock stays taken.")
        : L.T("What the batch took from the stock is returned.");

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

    private enum StageView
    {
        ByRecipe,
        ByTime,
    }
}

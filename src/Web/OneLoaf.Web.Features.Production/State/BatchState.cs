using Fluxor;
using OneLoaf.Web.Features.Production.Services;
using OneLoaf.Web.Shared.Api;
using OneLoaf.Web.Shared.Contracts.Core;
using OneLoaf.Web.Shared.State;
using OneLoaf.Web.Shared.State.Media;
using OneLoaf.Web.Shared.State.Notifications;

namespace OneLoaf.Web.Features.Production.State;

/// <summary>What a stage command does.</summary>
public enum StageCommandKind
{
    /// <summary>Start (US-23).</summary>
    Start,

    /// <summary>Complete (US-23).</summary>
    Complete,

    /// <summary>Skip an optional stage.</summary>
    Skip,

    /// <summary>More minutes for a running stage (US-24).</summary>
    Extend,

    /// <summary>New planned durations (US-21).</summary>
    Adjust,

    /// <summary>Back to the recipe's durations (US-21).</summary>
    Reset,
}

/// <summary>What a command on the comments of a batch does.</summary>
public enum CommentCommandKind
{
    /// <summary>Add a comment to the plan.</summary>
    Add,

    /// <summary>Change the text of a comment.</summary>
    Edit,

    /// <summary>Delete a comment.</summary>
    Delete,
}

/// <summary>Batch execution slice (US-21–25, US-31).</summary>
[FeatureState(Name = "Batch")]
public sealed record BatchState(
    Guid? BatchId, Loadable<BatchDto> Batch, Loadable<KneadingPlanDto> Plan, Guid? BusyStageId, bool BusyBatch, bool BusyComment = false)
{
    private BatchState()
        : this(null, Loadable<BatchDto>.Idle, Loadable<KneadingPlanDto>.Idle, null, false)
    {
    }

    /// <summary>Ingredients of the recipes in the quantities of the batch; loaded when the baker asks for them.</summary>
    public Loadable<BatchIngredientsDto> Ingredients { get; init; } = Loadable<BatchIngredientsDto>.Idle;
}

/// <summary>Intent: load the ingredients of the batch.</summary>
public sealed record LoadBatchIngredients(Guid Id);

/// <summary>Result: ingredients of the batch loaded.</summary>
public sealed record BatchIngredientsLoaded(Guid Id, Loadable<BatchIngredientsDto> Ingredients);

/// <summary>Intent: open a batch.</summary>
public sealed record OpenBatch(Guid Id);

/// <summary>Result: batch (and kneading plan) loaded.</summary>
public sealed record BatchLoaded(Guid Id, Loadable<BatchDto> Batch, Loadable<KneadingPlanDto> Plan);

/// <summary>
/// Intent: run a stage command; <paramref name="Durations"/> only for <see cref="StageCommandKind.Adjust"/>,
/// <paramref name="Minutes"/> only for <see cref="StageCommandKind.Extend"/>.
/// </summary>
public sealed record RunStageCommand(
    Guid BatchId, Guid StageId, StageCommandKind Kind, StageDurationRequest? Durations = null, int Minutes = 30);

/// <summary>Intent: stop the clock of the batch, or let its stages follow the clock again.</summary>
public sealed record SetBatchPaused(Guid BatchId, bool Paused);

/// <summary>Result: the batch is paused or resumed.</summary>
public sealed record BatchPauseChanged(BatchDto Batch);

/// <summary>
/// Intent: change the comments of the batch; <paramref name="CommentId"/> for all but
/// <see cref="CommentCommandKind.Add"/>, <paramref name="Text"/> for adding and editing.
/// </summary>
public sealed record RunCommentCommand(Guid BatchId, CommentCommandKind Kind, Guid? CommentId = null, string? Text = null);

/// <summary>Result: a comment is added or changed.</summary>
public sealed record CommentSaved(Guid BatchId, BatchCommentDto Comment);

/// <summary>Result: a comment is deleted.</summary>
public sealed record CommentDeleted(Guid BatchId, Guid CommentId);

/// <summary>Result: the API returned the updated batch.</summary>
public sealed record StageCommandDone(BatchDto Batch);

/// <summary>Result: a batch or stage command failed.</summary>
public sealed record BatchCommandFailed(ApiError Error);

/// <summary>Intent: complete the whole batch (US-31).</summary>
public sealed record CompleteBatch(Guid Id);

/// <summary>Intent: cancel the batch.</summary>
public sealed record CancelBatch(Guid Id, bool IngredientsUsed);

/// <summary>Intent: delete a batch that is not running; unused ingredients go back to the stock.</summary>
public sealed record DeleteBatch(Guid Id, bool IngredientsUsed);

/// <summary>Result: deleted; the page leaves for the calendar.</summary>
public sealed record BatchDeleted(Guid Id);

/// <summary>Result: cancelled.</summary>
public sealed record BatchCancelled(Guid Id);

/// <summary>Intent: save the actual durations as a variant of the recipe (US-25).</summary>
public sealed record SaveBatchAsVariant(Guid BatchId, Guid? ItemId, string? Title);

/// <summary>Result: variant created.</summary>
public sealed record BatchSavedAsVariant(SaveAsVariantResponse Response);

/// <summary>Reducers of <see cref="BatchState"/>.</summary>
public static class BatchReducers
{
    /// <summary>Opening; the same batch keeps showing while it reloads.</summary>
    [ReducerMethod]
    public static BatchState OnOpen(BatchState state, OpenBatch action) =>
        state.BatchId == action.Id
            ? state with { Batch = state.Batch.Reload() }
            : new BatchState(action.Id, new Loadable<BatchDto>.Loading(null), Loadable<KneadingPlanDto>.Idle, null, false);

    /// <summary>Loaded.</summary>
    [ReducerMethod]
    public static BatchState OnLoaded(BatchState state, BatchLoaded action) =>
        action.Id == state.BatchId ? state with { Batch = action.Batch, Plan = action.Plan } : state;

    /// <summary>A photo or video added to a stage of the recipe joins every stage of the batch that was planned from it.</summary>
    [ReducerMethod]
    public static BatchState OnMediaUploaded(BatchState state, StageMediaUploaded action) =>
        WithMedia(state, action.StageId, media => [.. media, action.Media]);

    /// <summary>A removed photo or video leaves the stages of the batch.</summary>
    [ReducerMethod]
    public static BatchState OnMediaRemoved(BatchState state, StageMediaRemoved action) =>
        WithMedia(state, action.StageId, media => [.. media.Where(m => m.Id != action.MediaId)]);

    private static BatchState WithMedia(BatchState state, Guid recipeStageId, Func<IReadOnlyList<StageMediaDto>, IReadOnlyList<StageMediaDto>> change) =>
        state.Batch switch
        {
            Loadable<BatchDto>.Loaded { Data: var batch } => state with { Batch = new Loadable<BatchDto>.Loaded(WithMedia(batch, recipeStageId, change)) },
            Loadable<BatchDto>.Loading { Previous: { } batch } => state with { Batch = new Loadable<BatchDto>.Loading(WithMedia(batch, recipeStageId, change)) },
            _ => state,
        };

    private static BatchDto WithMedia(BatchDto batch, Guid recipeStageId, Func<IReadOnlyList<StageMediaDto>, IReadOnlyList<StageMediaDto>> change) =>
        batch with
        {
            Items = [.. batch.Items.Select(item => item with
            {
                Stages = [.. item.Stages.Select(stage => stage.RecipeStageId == recipeStageId ? stage with { Media = change(stage.Media) } : stage)],
            })],
        };

    /// <summary>Loading the ingredients; the ones already shown stay while they reload.</summary>
    [ReducerMethod]
    public static BatchState OnLoadIngredients(BatchState state, LoadBatchIngredients action) =>
        action.Id == state.BatchId ? state with { Ingredients = state.Ingredients.Reload() } : state;

    /// <summary>Ingredients loaded.</summary>
    [ReducerMethod]
    public static BatchState OnIngredientsLoaded(BatchState state, BatchIngredientsLoaded action) =>
        action.Id == state.BatchId ? state with { Ingredients = action.Ingredients } : state;

    /// <summary>The stage is busy until the API answers (no double clicks).</summary>
    [ReducerMethod]
    public static BatchState OnStageCommand(BatchState state, RunStageCommand action) => state with { BusyStageId = action.StageId };

    /// <summary>The API's batch replaces the shown one.</summary>
    [ReducerMethod]
    public static BatchState OnStageDone(BatchState state, StageCommandDone action) =>
        action.Batch.Id == state.BatchId
            ? state with { Batch = new Loadable<BatchDto>.Loaded(action.Batch), BusyStageId = null }
            : state;

    /// <summary>Batch command runs.</summary>
    [ReducerMethod(typeof(SetBatchPaused))]
    public static BatchState OnSetPaused(BatchState state) => state with { BusyBatch = true };

    /// <summary>The paused or resumed batch replaces the shown one.</summary>
    [ReducerMethod]
    public static BatchState OnPauseChanged(BatchState state, BatchPauseChanged action) =>
        action.Batch.Id == state.BatchId
            ? state with { Batch = new Loadable<BatchDto>.Loaded(action.Batch), BusyBatch = false }
            : state with { BusyBatch = false };

    /// <summary>Comment command runs.</summary>
    [ReducerMethod(typeof(RunCommentCommand))]
    public static BatchState OnCommentCommand(BatchState state) => state with { BusyComment = true };

    /// <summary>The comment takes its place among the comments of the shown batch.</summary>
    [ReducerMethod]
    public static BatchState OnCommentSaved(BatchState state, CommentSaved action) =>
        WithComments(state, action.BatchId, comments => comments.Any(c => c.Id == action.Comment.Id)
            ? [.. comments.Select(c => c.Id == action.Comment.Id ? action.Comment : c)]
            : [.. comments, action.Comment]);

    /// <summary>The comment leaves the shown batch.</summary>
    [ReducerMethod]
    public static BatchState OnCommentDeleted(BatchState state, CommentDeleted action) =>
        WithComments(state, action.BatchId, comments => [.. comments.Where(c => c.Id != action.CommentId)]);

    /// <summary>A command failed.</summary>
    [ReducerMethod(typeof(BatchCommandFailed))]
    public static BatchState OnFailed(BatchState state) => state with { BusyStageId = null, BusyBatch = false, BusyComment = false };

    private static BatchState WithComments(
        BatchState state, Guid batchId, Func<IReadOnlyList<BatchCommentDto>, IReadOnlyList<BatchCommentDto>> change) =>
        state.BatchId == batchId && state.Batch.Value is { } batch
            ? state with { Batch = new Loadable<BatchDto>.Loaded(batch with { Comments = change(batch.Comments ?? []) }), BusyComment = false }
            : state with { BusyComment = false };

    /// <summary>Batch command runs.</summary>
    [ReducerMethod(typeof(CompleteBatch))]
    public static BatchState OnComplete(BatchState state) => state with { BusyBatch = true };

    /// <summary>Batch command runs.</summary>
    [ReducerMethod(typeof(CancelBatch))]
    public static BatchState OnCancel(BatchState state) => state with { BusyBatch = true };

    /// <summary>A command runs.</summary>
    [ReducerMethod(typeof(DeleteBatch))]
    public static BatchState OnDelete(BatchState state) => state with { BusyBatch = true };

    /// <summary>Deleted.</summary>
    [ReducerMethod(typeof(BatchDeleted))]
    public static BatchState OnDeleted(BatchState state) => state with { BusyBatch = false };

    /// <summary>Batch command runs.</summary>
    [ReducerMethod(typeof(SaveBatchAsVariant))]
    public static BatchState OnSaveAsVariant(BatchState state) => state with { BusyBatch = true };

    /// <summary>The batch reloads after completion.</summary>
    [ReducerMethod(typeof(BatchCompleted))]
    public static BatchState OnCompleted(BatchState state) => state with { BusyBatch = false };

    /// <summary>The batch reloads after cancel.</summary>
    [ReducerMethod(typeof(BatchCancelled))]
    public static BatchState OnCancelled(BatchState state) => state with { BusyBatch = false };

    /// <summary>Variant saved.</summary>
    [ReducerMethod(typeof(BatchSavedAsVariant))]
    public static BatchState OnVariant(BatchState state) => state with { BusyBatch = false };
}

/// <summary>Side effects of batch execution.</summary>
public sealed class BatchEffects(IProductionApi api, IState<BatchState> state)
{
    /// <summary>
    /// Loads the batch and its kneading plan in parallel. A batch that was running on the page and comes back done
    /// was completed by the API when its last stage ended.
    /// </summary>
    [EffectMethod]
    public async Task HandleOpen(OpenBatch action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        var wasRunning = WasRunning(action.Id);
        var batch = api.GetBatchAsync(action.Id);
        var plan = api.GetKneadingPlanAsync(action.Id);
        var loaded = (await batch).ToLoadable();
        dispatcher.Dispatch(new BatchLoaded(action.Id, loaded, (await plan).ToLoadable()));
        if (wasRunning && loaded.Value is { } current)
        {
            AnnounceIfCompleted(current, dispatcher);
        }
    }

    /// <summary>Loads the ingredients of the batch.</summary>
    [EffectMethod]
    public async Task HandleLoadIngredients(LoadBatchIngredients action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        dispatcher.Dispatch(new BatchIngredientsLoaded(action.Id, (await api.GetBatchIngredientsAsync(action.Id)).ToLoadable()));
    }

    /// <summary>Runs the stage command; a 409 (stage already running, wrong state) reloads the batch.</summary>
    [EffectMethod]
    public async Task HandleStageCommand(RunStageCommand action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        var none = new StageActionRequest(null, null);
        var result = action.Kind switch
        {
            StageCommandKind.Start => await api.StageActionAsync(action.BatchId, action.StageId, "start", none),
            StageCommandKind.Complete => await api.StageActionAsync(action.BatchId, action.StageId, "complete", none),
            StageCommandKind.Skip => await api.StageActionAsync(action.BatchId, action.StageId, "skip", none),
            StageCommandKind.Extend => await api.ExtendStageAsync(action.BatchId, action.StageId, action.Minutes),
            StageCommandKind.Adjust => await api.ChangeDurationsAsync(action.BatchId, action.StageId, action.Durations!),
            StageCommandKind.Reset => await api.ResetStageAsync(action.BatchId, action.StageId),
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };
        switch (result)
        {
            case ApiResult<BatchDto>.Success { Value: var batch }:
                dispatcher.Dispatch(new StageCommandDone(batch));
                AnnounceIfCompleted(batch, dispatcher);
                break;
            case ApiResult<BatchDto>.Failure { Error: var error }:
                Fail(error, dispatcher, reloadBatchId: error.Kind == ApiErrorKind.Conflict ? action.BatchId : null);
                break;
        }
    }

    /// <summary>Pauses or resumes the batch; a 409 (paused meanwhile, finished) reloads the batch.</summary>
    [EffectMethod]
    public async Task HandleSetPaused(SetBatchPaused action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        switch (await api.SetPausedAsync(action.BatchId, action.Paused))
        {
            case ApiResult<BatchDto>.Success { Value: var batch }:
                dispatcher.Dispatch(new BatchPauseChanged(batch));
                break;
            case ApiResult<BatchDto>.Failure { Error: var error }:
                Fail(error, dispatcher, reloadBatchId: error.Kind == ApiErrorKind.Conflict ? action.BatchId : null);
                break;
        }
    }

    /// <summary>Adds, changes or deletes a comment; a 404 or 409 (deleted meanwhile, not started) reloads the batch.</summary>
    [EffectMethod]
    public async Task HandleCommentCommand(RunCommentCommand action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ApiError? error;
        if (action.Kind == CommentCommandKind.Delete)
        {
            var deleted = await api.DeleteCommentAsync(action.BatchId, action.CommentId!.Value);
            error = (deleted as ApiResult.Failure)?.Error;
            if (error is null)
            {
                dispatcher.Dispatch(new CommentDeleted(action.BatchId, action.CommentId.Value));
            }
        }
        else
        {
            var saved = action.Kind == CommentCommandKind.Add
                ? await api.AddCommentAsync(action.BatchId, action.Text!)
                : await api.UpdateCommentAsync(action.BatchId, action.CommentId!.Value, action.Text!);
            error = (saved as ApiResult<BatchCommentDto>.Failure)?.Error;
            if (saved is ApiResult<BatchCommentDto>.Success { Value: var comment })
            {
                dispatcher.Dispatch(new CommentSaved(action.BatchId, comment));
            }
        }

        if (error is not null)
        {
            Fail(error, dispatcher, reloadBatchId: error.Kind is ApiErrorKind.Conflict or ApiErrorKind.NotFound ? action.BatchId : null);
        }
    }

    /// <summary>Completes the batch; the bake record is created by the API (US-31).</summary>
    [EffectMethod]
    public async Task HandleComplete(CompleteBatch action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        switch (await api.CompleteBatchAsync(action.Id))
        {
            case ApiResult<CompleteBatchResponse>.Success { Value: var done }:
                dispatcher.Dispatch(new BatchCompleted(action.Id, done.BakeRecordId));
                dispatcher.Dispatch(new ShowToast(done.BakeRecordId is { } record
                    ? Toast.Success(L.T("Batch completed — rate it in your history"), L.T("Rate the bake"), $"history/{record}")
                    : Toast.Success(L.T("Batch completed"))));
                if (await api.GetBatchAsync(action.Id) is ApiResult<BatchDto>.Success { Value: var batch })
                {
                    dispatcher.Dispatch(new BatchLoaded(action.Id, new Loadable<BatchDto>.Loaded(batch), state.Value.Plan));
                }

                break;
            case ApiResult<CompleteBatchResponse>.Failure { Error: var error }:
                Fail(error, dispatcher, reloadBatchId: null);
                break;
        }
    }

    /// <summary>Cancels the batch.</summary>
    [EffectMethod]
    public async Task HandleCancel(CancelBatch action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        switch (await api.CancelBatchAsync(action.Id, action.IngredientsUsed))
        {
            case ApiResult.Failure { Error: var error }:
                Fail(error, dispatcher, reloadBatchId: null);
                break;
            default:
                dispatcher.Dispatch(new BatchCancelled(action.Id));
                dispatcher.Dispatch(new ShowToast(Toast.Info(action.IngredientsUsed ? L.T("Batch cancelled") : L.T("Batch cancelled, ingredients returned to the stock"))));
                dispatcher.Dispatch(new OpenBatch(action.Id));
                break;
        }
    }

    /// <summary>Deletes the batch; a running batch is refused by the API (409).</summary>
    [EffectMethod]
    public async Task HandleDelete(DeleteBatch action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        switch (await api.DeleteBatchAsync(action.Id, action.IngredientsUsed))
        {
            case ApiResult.Failure { Error: var error }:
                Fail(error, dispatcher, reloadBatchId: action.Id);
                break;
            default:
                dispatcher.Dispatch(new BatchDeleted(action.Id));
                dispatcher.Dispatch(new ShowToast(Toast.Info(action.IngredientsUsed ? L.T("Batch deleted") : L.T("Batch deleted, ingredients returned to the stock"))));
                break;
        }
    }

    /// <summary>Saves the actual durations as a recipe variant (US-25).</summary>
    [EffectMethod]
    public async Task HandleSaveAsVariant(SaveBatchAsVariant action, IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(dispatcher);
        switch (await api.SaveAsVariantAsync(action.BatchId, new SaveAsVariantRequest(action.ItemId, action.Title)))
        {
            case ApiResult<SaveAsVariantResponse>.Success { Value: var response }:
                dispatcher.Dispatch(new BatchSavedAsVariant(response));
                dispatcher.Dispatch(new RecipesChanged());
                dispatcher.Dispatch(new ShowToast(Toast.Success(L.T("Variant “{0}” saved", response.Recipe.Title), L.T("Open recipe"), $"recipes/{response.Recipe.Id}")));
                break;
            case ApiResult<SaveAsVariantResponse>.Failure { Error: var error }:
                Fail(error, dispatcher, reloadBatchId: null);
                break;
        }
    }

    private bool WasRunning(Guid id) =>
        state.Value.Batch.Value is { Status: BatchStatuses.InProgress } shown && shown.Id == id;

    /// <summary>The end of the last stage completes the batch (US-31): History reloads and the baker is told.</summary>
    private static void AnnounceIfCompleted(BatchDto batch, IDispatcher dispatcher)
    {
        if (batch.Status != BatchStatuses.Done)
        {
            return;
        }

        dispatcher.Dispatch(new BatchCompleted(batch.Id, batch.BakeRecordId));
        dispatcher.Dispatch(new ShowToast(batch.BakeRecordId is { } record
            ? Toast.Success(L.T("Batch completed — rate it in your history"), L.T("Rate the bake"), $"history/{record}")
            : Toast.Success(L.T("Batch completed"))));
    }

    private static void Fail(ApiError error, IDispatcher dispatcher, Guid? reloadBatchId)
    {
        dispatcher.Dispatch(new BatchCommandFailed(error));
        dispatcher.Dispatch(new ShowToast(Toast.Error(error)));
        if (reloadBatchId is { } id)
        {
            dispatcher.Dispatch(new OpenBatch(id));
        }
    }
}

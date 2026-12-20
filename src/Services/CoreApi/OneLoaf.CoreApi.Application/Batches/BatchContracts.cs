using OneLoaf.CoreApi.Application.Calculations;
using OneLoaf.CoreApi.Application.Common;
using OneLoaf.CoreApi.Application.Recipes;
using OneLoaf.Domain;

namespace OneLoaf.CoreApi.Application.Batches;

/// <summary>Item of a batch request: a recipe, a number of loaves and the starter to use.</summary>
/// <param name="RecipeId">Recipe or variant of the user.</param>
/// <param name="Loaves">Number of loaves, 1-1000.</param>
/// <param name="StarterId">Starter of the user.</param>
/// <param name="RemindToFeedStarter">
/// Remind to feed the starter early enough to be ripe for kneading: its time to peak before the first kneading stage.
/// </param>
public sealed record BatchItemRequest(Guid RecipeId, int Loaves, Guid? StarterId = null, bool RemindToFeedStarter = false)
{
    /// <summary>
    /// How long before kneading the reminder is due: the time to peak of the starter, filled in by the service.
    /// Not part of the request body.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int? StarterReminderMinutes { get; init; }
}

/// <summary>Body of <c>POST /batches</c>, <c>POST /batches/preview</c> and <c>PUT /batches/{id}</c> (US-20).</summary>
/// <param name="Name">Batch name.</param>
/// <param name="PlannedStartAt">Planned start, ISO 8601 with offset.</param>
/// <param name="Items">Items, at least one.</param>
/// <param name="PriceDate">Date of the prices for the planned cost; defaults to today in the kitchen time zone.</param>
/// <param name="Notes">Notes.</param>
/// <param name="Source">manual (form) or assistant (confirmed proposal, US-34).</param>
/// <param name="IngredientScale">
/// Share of the recipe quantities to use, 0.01-1; below 1 the loaves stay and the dough shrinks (baking from what is
/// in stock). Defaults to 1.
/// </param>
public sealed record BatchRequest(
    string Name, DateTimeOffset PlannedStartAt, IReadOnlyList<BatchItemRequest> Items, DateOnly? PriceDate = null,
    string? Notes = null, BatchSource Source = BatchSource.Manual, decimal? IngredientScale = null);

/// <summary>An ingredient the stock does not cover for a batch.</summary>
/// <param name="IngredientId">Ingredient.</param>
/// <param name="Name">Name.</param>
/// <param name="UnitCode">Unit of the quantities.</param>
/// <param name="Needed">Quantity the batch takes with its ingredient scale.</param>
/// <param name="Available">Stock before the batch.</param>
/// <param name="Missing">Needed minus available.</param>
public sealed record StockShortageDto(Guid IngredientId, string Name, string UnitCode, decimal Needed, decimal Available, decimal Missing);

/// <summary>Stock check of a batch plan: what is missing and what the stock is enough for.</summary>
/// <param name="Shortages">Ingredients with kept stock that do not cover the batch; empty when the stock is enough.</param>
/// <param name="MaxLoaves">Largest number of loaves the stock covers at full quantities; only for a batch of one item.</param>
/// <param name="MaxScale">Largest ingredient scale the stock covers with the planned loaves; null when nothing can be baked.</param>
public sealed record BatchStockDto(IReadOnlyList<StockShortageDto> Shortages, int? MaxLoaves, decimal? MaxScale);

/// <summary>A stock-kept ingredient of a batch as returned by <c>fn_batch_stock_check</c>.</summary>
/// <param name="IngredientId">Ingredient.</param>
/// <param name="Name">Name.</param>
/// <param name="UnitCode">Unit.</param>
/// <param name="NeededFull">Quantity for the full recipe.</param>
/// <param name="Needed">Quantity with the ingredient scale of the batch.</param>
/// <param name="Available">Stock.</param>
public sealed record BatchStockRow(Guid IngredientId, string Name, string UnitCode, decimal NeededFull, decimal Needed, decimal Available);

/// <summary>Planned and actual data of a batch stage.</summary>
/// <param name="Id">Stage id.</param>
/// <param name="SortOrder">Order.</param>
/// <param name="Name">Name at planning time.</param>
/// <param name="StageTypeCode">Stage type.</param>
/// <param name="PlannedMinMinutes">Planned minimum duration (may be changed for this batch).</param>
/// <param name="PlannedMaxMinutes">Planned maximum duration.</param>
/// <param name="PlannedStartAt">Planned start.</param>
/// <param name="PlannedEndMinAt">Planned earliest end.</param>
/// <param name="PlannedEndMaxAt">Planned latest end.</param>
/// <param name="ActualStartAt">Actual start.</param>
/// <param name="ActualEndAt">Actual end.</param>
/// <param name="Status">pending, running, done, skipped.</param>
/// <param name="ExtendedMinutes">Minutes added with "+30 min".</param>
/// <param name="IsOverridden">Durations changed for this batch only.</param>
/// <param name="ActualTemperatureC">Measured temperature.</param>
/// <param name="Note">Note of the baker.</param>
/// <param name="StepNo">Number of the recipe stage in the item; the loads of one stage share it.</param>
/// <param name="EquipmentId">Oven or mixer of a load.</param>
/// <param name="EquipmentName">Name of the oven or mixer.</param>
/// <param name="LoadNo">Number of the load of an oven or mixer stage, from 1; null for a stage without loads.</param>
/// <param name="LoadCount">Loads of the stage.</param>
/// <param name="Loaves">Loaves in an oven load.</param>
/// <param name="DoughWeightG">Dough in a mixer load, g.</param>
/// <param name="PreheatStartAt">When to switch the oven on so that it is hot for this load; null when it is already hot.</param>
/// <param name="Instructions">What to do at this stage, from the recipe as it is now.</param>
/// <param name="TemperatureC">Temperature of the stage in the recipe.</param>
/// <param name="Media">Photos and videos of the stage, from the recipe as it is now.</param>
/// <param name="RecipeStageId">Stage of the recipe the plan was built from; photos and videos are added to it.</param>
/// <param name="PausedSeconds">Time the stage stood still while the batch was paused, seconds; not part of its duration.</param>
public sealed record BatchStageDto(
    Guid Id, int SortOrder, string Name, string StageTypeCode, int PlannedMinMinutes, int PlannedMaxMinutes,
    DateTimeOffset PlannedStartAt, DateTimeOffset PlannedEndMinAt, DateTimeOffset PlannedEndMaxAt,
    DateTimeOffset? ActualStartAt, DateTimeOffset? ActualEndAt, StageStatus Status, int ExtendedMinutes, bool IsOverridden,
    decimal? ActualTemperatureC, string? Note, int StepNo = 0, Guid? EquipmentId = null, string? EquipmentName = null,
    int? LoadNo = null, int? LoadCount = null, int? Loaves = null, decimal? DoughWeightG = null,
    DateTimeOffset? PreheatStartAt = null, string? Instructions = null, decimal? TemperatureC = null,
    IReadOnlyList<StageMediaDto>? Media = null, Guid? RecipeStageId = null, int PausedSeconds = 0);

/// <summary>Ingredients of the recipes of a batch in the quantities of the batch.</summary>
/// <param name="BatchId">Batch.</param>
/// <param name="Items">One entry per recipe of the batch.</param>
public sealed record BatchIngredientsDto(Guid BatchId, IReadOnlyList<BatchItemIngredientsDto> Items);

/// <summary>Ingredients of one recipe of a batch.</summary>
/// <param name="ItemId">Batch item.</param>
/// <param name="RecipeId">Recipe.</param>
/// <param name="RecipeTitle">Recipe title.</param>
/// <param name="Loaves">Loaves of the item.</param>
/// <param name="Ingredients">Quantities for the loaves of the item with the ingredient scale of the batch.</param>
public sealed record BatchItemIngredientsDto(
    Guid ItemId, Guid RecipeId, string RecipeTitle, int Loaves, IReadOnlyList<ScaledIngredientDto> Ingredients);

/// <summary>Item of a batch with the figures computed by the plan.</summary>
/// <param name="Id">Item id.</param>
/// <param name="RecipeId">Recipe.</param>
/// <param name="RecipeTitle">Recipe title.</param>
/// <param name="Loaves">Loaves.</param>
/// <param name="StarterId">Starter.</param>
/// <param name="StarterAmountG">Starter to prepare, g.</param>
/// <param name="KneadingCycles">Kneading cycles for the bowl; null when no bowl is set.</param>
/// <param name="StarterReminderMinutes">Feeding reminder before kneading, minutes (the time to peak of the starter); null = no reminder.</param>
/// <param name="SortOrder">Order.</param>
/// <param name="Stages">Stages in order.</param>
public sealed record BatchItemDto(
    Guid Id, Guid RecipeId, string RecipeTitle, int Loaves, Guid? StarterId, decimal? StarterAmountG, int? KneadingCycles,
    int? StarterReminderMinutes, int SortOrder, IReadOnlyList<BatchStageDto> Stages);

/// <summary>A production batch with its plan (US-20) and progress (US-23).</summary>
/// <param name="Id">Batch id (empty for a preview).</param>
/// <param name="Name">Name.</param>
/// <param name="Status">planned, in_progress, done, cancelled.</param>
/// <param name="Source">manual or assistant.</param>
/// <param name="PlannedStartAt">Planned start.</param>
/// <param name="PlannedReadyFrom">Start of the ready window.</param>
/// <param name="PlannedReadyTo">End of the ready window.</param>
/// <param name="ActualStartAt">Actual start.</param>
/// <param name="CompletedAt">Completion time.</param>
/// <param name="PriceDate">Price date of the planned cost.</param>
/// <param name="TotalCost">Planned cost; null when prices are missing.</param>
/// <param name="Currency">Currency.</param>
/// <param name="Notes">Notes.</param>
/// <param name="Items">Items with stages.</param>
/// <param name="BakeRecordId">History record of a completed batch.</param>
/// <param name="IngredientScale">Share of the recipe quantities that is used, 0-1.</param>
/// <param name="Stock">Stock check, returned by preview, create and re-plan when a stock-kept ingredient is used.</param>
/// <param name="PausedAt">When the batch was paused; null while its stages follow the clock.</param>
/// <param name="Comments">Notes of the baker in the plan, oldest first.</param>
public sealed record BatchDto(
    Guid Id, string Name, BatchStatus Status, BatchSource Source, DateTimeOffset PlannedStartAt,
    DateTimeOffset? PlannedReadyFrom, DateTimeOffset? PlannedReadyTo, DateTimeOffset? ActualStartAt,
    DateTimeOffset? CompletedAt, DateOnly PriceDate, decimal? TotalCost, string Currency, string? Notes,
    IReadOnlyList<BatchItemDto> Items, Guid? BakeRecordId, decimal IngredientScale = 1m, BatchStockDto? Stock = null,
    DateTimeOffset? PausedAt = null, IReadOnlyList<BatchCommentDto>? Comments = null);

/// <summary>A note of the baker in the plan of a batch.</summary>
/// <param name="Id">Comment id.</param>
/// <param name="Text">Text.</param>
/// <param name="CreatedAt">When it was written.</param>
public sealed record BatchCommentDto(Guid Id, string Text, DateTimeOffset CreatedAt);

/// <summary>Body of <c>POST /batches/{id}/comments</c> and <c>PUT /batches/{id}/comments/{commentId}</c>.</summary>
/// <param name="Text">Text, up to 1000 characters.</param>
public sealed record BatchCommentRequest(string Text);

/// <summary>Batch in the calendar (US-26).</summary>
/// <param name="Id">Batch id.</param>
/// <param name="Name">Name.</param>
/// <param name="Status">Status.</param>
/// <param name="PlannedStartAt">Planned start.</param>
/// <param name="PlannedReadyFrom">Start of the ready window.</param>
/// <param name="PlannedReadyTo">End of the ready window.</param>
/// <param name="TotalLoaves">Loaves over all items.</param>
public sealed record BatchSummaryDto(
    Guid Id, string Name, BatchStatus Status, DateTimeOffset PlannedStartAt, DateTimeOffset? PlannedReadyFrom,
    DateTimeOffset? PlannedReadyTo, int TotalLoaves);

/// <summary>Query of <c>GET /batches</c> (calendar).</summary>
/// <param name="From">Planned start from (inclusive).</param>
/// <param name="To">Planned start to (exclusive).</param>
/// <param name="Status">Only this status: planned, in_progress, done or cancelled.</param>
/// <param name="Page">Page, from 1.</param>
/// <param name="PageSize">Page size, 1-100.</param>
public sealed record BatchListQuery(
    DateTimeOffset? From = null, DateTimeOffset? To = null, string? Status = null, int Page = 1,
    int PageSize = Paging.DefaultPageSize);

/// <summary>Body of the stage actions start/complete/skip (US-23).</summary>
/// <param name="ActualTemperatureC">Measured temperature.</param>
/// <param name="Note">Note.</param>
public sealed record StageActionRequest(decimal? ActualTemperatureC = null, string? Note = null);

/// <summary>Body of <c>POST .../extend</c> (US-24).</summary>
/// <param name="Minutes">Minutes to add, 1-1440.</param>
public sealed record ExtendStageRequest(int Minutes = 30);

/// <summary>Body of <c>PATCH .../stages/{stageId}</c> (US-21): durations for this batch only.</summary>
/// <param name="PlannedMinMinutes">Minimum duration.</param>
/// <param name="PlannedMaxMinutes">Maximum duration.</param>
public sealed record StageDurationRequest(int PlannedMinMinutes, int PlannedMaxMinutes);

/// <summary>Result of <c>POST /batches/{id}/complete</c> (US-31).</summary>
/// <param name="BakeRecordId">History record created by the database.</param>
public sealed record CompleteBatchResponse(Guid? BakeRecordId);

/// <summary>Kneads of the same dough merged across items (US-22).</summary>
/// <param name="RecipeId">Recipe (the dough).</param>
/// <param name="RecipeTitle">Recipe title.</param>
/// <param name="ItemIds">Items of the batch made from this dough.</param>
/// <param name="Loaves">Loaves over these items.</param>
/// <param name="DoughWeightG">Dough weight of all loaves, g.</param>
/// <param name="SeparateCycles">Cycles when each item is kneaded on its own; null when no bowl is set.</param>
/// <param name="MergedCycles">Cycles when the dough is kneaded together; null when no bowl is set.</param>
/// <param name="Explanation">Why the kneads can or cannot be merged.</param>
public sealed record KneadingGroupDto(
    Guid RecipeId, string RecipeTitle, IReadOnlyList<Guid> ItemIds, int Loaves, decimal DoughWeightG, int? SeparateCycles,
    int? MergedCycles, string Explanation);

/// <summary>Kneading plan of a batch (US-22).</summary>
/// <param name="BatchId">Batch.</param>
/// <param name="Groups">One group per dough.</param>
/// <param name="TotalSeparateCycles">Cycles without merging.</param>
/// <param name="TotalMergedCycles">Cycles with merging.</param>
public sealed record KneadingPlanDto(Guid BatchId, IReadOnlyList<KneadingGroupDto> Groups, int? TotalSeparateCycles, int? TotalMergedCycles);

/// <summary>A batch to insert and plan.</summary>
/// <param name="Name">Name.</param>
/// <param name="Source">Source.</param>
/// <param name="PlannedStartAt">Planned start.</param>
/// <param name="PriceDate">Price date.</param>
/// <param name="Currency">Currency of the kitchen.</param>
/// <param name="Notes">Notes.</param>
/// <param name="Items">Items.</param>
/// <param name="IngredientScale">Share of the recipe quantities to use.</param>
public sealed record NewBatch(
    string Name, BatchSource Source, DateTimeOffset PlannedStartAt, DateOnly PriceDate, string Currency, string? Notes,
    IReadOnlyList<BatchItemRequest> Items, decimal IngredientScale = 1m);

/// <summary>What the stage actions need to check.</summary>
/// <param name="StageId">Stage.</param>
/// <param name="Status">Stage status.</param>
/// <param name="BatchStatus">Status of the batch.</param>
/// <param name="RecipeStageId">Recipe stage the plan was built from.</param>
/// <param name="PlannedMinMinutes">Planned minimum.</param>
/// <param name="PlannedMaxMinutes">Planned maximum.</param>
/// <param name="BatchPaused">True while the batch is paused.</param>
public sealed record StageState(
    Guid StageId, StageStatus Status, BatchStatus BatchStatus, Guid? RecipeStageId, int PlannedMinMinutes, int PlannedMaxMinutes,
    bool BatchPaused = false);

/// <summary>Where a batch is in its life cycle.</summary>
/// <param name="Status">Status.</param>
/// <param name="Paused">True while the batch is paused.</param>
public sealed record BatchState(BatchStatus Status, bool Paused);

/// <summary>A batch completed by the clock tick.</summary>
/// <param name="BatchId">Batch.</param>
/// <param name="OwnerId">Owner.</param>
/// <param name="BakeRecordId">History record created by the database.</param>
public sealed record CompletedBatch(Guid BatchId, Guid OwnerId, Guid? BakeRecordId);

/// <summary>Item data used by the kneading planner.</summary>
/// <param name="ItemId">Item.</param>
/// <param name="RecipeId">Recipe.</param>
/// <param name="RecipeTitle">Title.</param>
/// <param name="Loaves">Loaves.</param>
/// <param name="KneadingCycles">Cycles stored by the plan for this item alone.</param>
public sealed record KneadingItem(Guid ItemId, Guid RecipeId, string RecipeTitle, int Loaves, int? KneadingCycles);

/// <summary>Data access for batches; scoped to the owner. Planning runs <c>sp_build_batch_plan</c>.</summary>
public interface IBatchRepository
{
    /// <summary>Calendar page ordered by planned start.</summary>
    Task<PagedResult<BatchSummaryDto>> ListAsync(Guid ownerId, BatchListQuery query, CancellationToken cancellationToken);

    /// <summary>The batch with items and stages, or null.</summary>
    Task<BatchDto?> GetAsync(Guid ownerId, Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Inserts the batch and its items and runs <c>sp_build_batch_plan</c> in one transaction; with
    /// <paramref name="save"/> = false the transaction is rolled back and only the plan is returned. A saved batch
    /// takes its ingredients from the stock (<c>sp_apply_batch_stock</c>); the plan carries the stock check.
    /// </summary>
    Task<BatchDto> PlanAsync(Guid ownerId, NewBatch batch, bool save, CancellationToken cancellationToken);

    /// <summary>Replaces the items of a planned batch and plans it again; null when not found.</summary>
    Task<BatchDto?> ReplanAsync(Guid ownerId, Guid id, NewBatch batch, CancellationToken cancellationToken);

    /// <summary>Status of the batch, or null.</summary>
    Task<BatchStatus?> GetStatusAsync(Guid ownerId, Guid id, CancellationToken cancellationToken);

    /// <summary>Status of a batch and whether it is paused.</summary>
    Task<BatchState?> GetStateAsync(Guid ownerId, Guid id, CancellationToken cancellationToken);

    /// <summary>Pauses a batch in progress with <c>sp_pause_batch</c>.</summary>
    Task PauseAsync(Guid id, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>Resumes a paused batch with <c>sp_resume_batch</c>: what is left moves by the time of the pause.</summary>
    Task ResumeAsync(Guid id, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>Adds a comment to a batch.</summary>
    Task<BatchCommentDto> AddCommentAsync(Guid batchId, string text, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>Changes the text of a comment; null when the user's batch has no such comment.</summary>
    Task<BatchCommentDto?> UpdateCommentAsync(Guid ownerId, Guid batchId, Guid commentId, string text, CancellationToken cancellationToken);

    /// <summary>Deletes a comment; false when the user's batch has no such comment.</summary>
    Task<bool> DeleteCommentAsync(Guid ownerId, Guid batchId, Guid commentId, CancellationToken cancellationToken);

    /// <summary>Changes the status (the database checks the life cycle and creates the history record on done).</summary>
    Task SetStatusAsync(Guid ownerId, Guid id, BatchStatus status, CancellationToken cancellationToken);

    /// <summary>
    /// Cancels the batch; with <paramref name="returnStock"/> the ingredients it took go back to the stock
    /// (<c>sp_return_batch_stock</c>) in the same transaction.
    /// </summary>
    Task CancelAsync(Guid ownerId, Guid id, bool returnStock, CancellationToken cancellationToken);

    /// <summary>Deletes the batch, first returning its ingredients to the stock when asked; false when not found.</summary>
    Task<bool> DeleteAsync(Guid ownerId, Guid id, bool returnStock, CancellationToken cancellationToken);

    /// <summary>History record of a batch.</summary>
    Task<Guid?> GetBakeRecordIdAsync(Guid batchId, CancellationToken cancellationToken);

    /// <summary>Refreshes <c>mv_bake_statistics</c>.</summary>
    Task RefreshStatisticsAsync(CancellationToken cancellationToken);

    /// <summary>The stage of an owned batch, or null.</summary>
    Task<StageState?> GetStageAsync(Guid ownerId, Guid batchId, Guid stageId, CancellationToken cancellationToken);

    /// <summary>
    /// Starts the stage at <paramref name="at"/> and, in every other item of the batch that has no running stage, its
    /// first pending stage (<c>sp_start_batch_stage</c>, <c>sp_start_batch</c>): the plan is counted from that moment
    /// and the batch moves to in_progress.
    /// </summary>
    Task StartStageAsync(Guid stageId, DateTimeOffset at, StageActionRequest action, CancellationToken cancellationToken);

    /// <summary>
    /// Ends the running stage at <paramref name="at"/> (<c>sp_complete_batch_stage</c>): the next stage of the item
    /// starts at the same moment, and the batch is completed when that was its last stage.
    /// </summary>
    Task CompleteStageAsync(Guid stageId, DateTimeOffset at, StageActionRequest action, CancellationToken cancellationToken);

    /// <summary>
    /// The clock tick (<c>fn_advance_batches</c>): ends every running stage whose latest planned end is not after
    /// <paramref name="now"/>, starts the following stages and completes finished batches of all users. Returns the
    /// batches it completed.
    /// </summary>
    Task<IReadOnlyList<CompletedBatch>> AdvanceAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Marks the stage as skipped.</summary>
    Task SkipStageAsync(Guid stageId, DateTimeOffset at, StageActionRequest action, CancellationToken cancellationToken);

    /// <summary>Runs <c>sp_extend_batch_stage</c>.</summary>
    Task ExtendStageAsync(Guid stageId, int minutes, CancellationToken cancellationToken);

    /// <summary>
    /// Sets the planned durations of a pending stage and shifts the following pending stages and the ready window by
    /// the change of the minimum duration, the same way an extension shifts them.
    /// </summary>
    Task ChangeStageDurationsAsync(Guid stageId, int minMinutes, int maxMinutes, bool overridden, CancellationToken cancellationToken);

    /// <summary>Durations of the recipe stage, or null when it no longer exists.</summary>
    Task<(int Min, int Max)?> GetRecipeStageDurationsAsync(Guid recipeStageId, CancellationToken cancellationToken);

    /// <summary>Items of an owned batch for the kneading plan; null when the batch is not found.</summary>
    Task<IReadOnlyList<KneadingItem>?> GetKneadingItemsAsync(Guid ownerId, Guid batchId, CancellationToken cancellationToken);

    /// <summary>
    /// Figures per recipe of the batch for the merged loaves and the ingredient scale of the batch
    /// (<c>fn_batch_kneading_figures</c>).
    /// </summary>
    Task<IReadOnlyDictionary<Guid, ProductionFigures>> GetKneadingFiguresAsync(Guid batchId, CancellationToken cancellationToken);
}

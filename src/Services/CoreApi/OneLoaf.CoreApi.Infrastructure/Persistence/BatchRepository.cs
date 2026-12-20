using Microsoft.EntityFrameworkCore;
using OneLoaf.CoreApi.Application.Batches;
using OneLoaf.CoreApi.Application.Calculations;
using OneLoaf.CoreApi.Application.Common;
using OneLoaf.CoreApi.Application.Recipes;
using OneLoaf.Domain;
using OneLoaf.Domain.Entities;
using OneLoaf.Infrastructure.Persistence;
using OneLoaf.SharedKernel.Text;

namespace OneLoaf.CoreApi.Infrastructure.Persistence;

/// <summary>
/// EF Core implementation of <see cref="IBatchRepository"/>. The plan (stages, kneading, starter, reminders, ready
/// window, cost) is built by <c>sp_build_batch_plan</c> in the same transaction as the insert.
/// </summary>
public sealed class BatchRepository(OneLoafDbContext db) : IBatchRepository
{
    /// <inheritdoc />
    public async Task<PagedResult<BatchSummaryDto>> ListAsync(Guid ownerId, BatchListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var batches = db.Batches.AsNoTracking().Where(b => b.OwnerId == ownerId);
        if (query.From is { } from)
        {
            var fromUtc = from.UtcDateTime;
            batches = batches.Where(b => b.PlannedStartAt >= fromUtc);
        }

        if (query.To is { } to)
        {
            var toUtc = to.UtcDateTime;
            batches = batches.Where(b => b.PlannedStartAt < toUtc);
        }

        if (WireEnumNames.ParseOrNull<BatchStatus>(query.Status) is { } status)
        {
            batches = batches.Where(b => b.Status == status);
        }

        var total = await batches.CountAsync(cancellationToken);
        var rows = await batches.OrderBy(b => b.PlannedStartAt).ThenBy(b => b.Id)
            .Skip(Paging.Skip(query.Page, query.PageSize)).Take(query.PageSize)
            .Select(b => new
            {
                b.Id,
                b.Name,
                b.Status,
                b.PlannedStartAt,
                b.PlannedReadyFrom,
                b.PlannedReadyTo,
                Loaves = b.Items.Sum(i => i.Loaves),
            })
            .ToListAsync(cancellationToken);
        var items = rows.Select(b => new BatchSummaryDto(b.Id, b.Name, b.Status, Utc(b.PlannedStartAt), Utc(b.PlannedReadyFrom),
            Utc(b.PlannedReadyTo), b.Loaves)).ToList();
        return new PagedResult<BatchSummaryDto>(items, query.Page, query.PageSize, total);
    }

    /// <inheritdoc />
    public async Task<BatchDto?> GetAsync(Guid ownerId, Guid id, CancellationToken cancellationToken)
    {
        var batch = await db.Batches.AsNoTracking()
            .Include(b => b.Comments)
            .Include(b => b.Items).ThenInclude(i => i.Recipe)
            .Include(b => b.Items).ThenInclude(i => i.Stages).ThenInclude(s => s.Equipment)
            .Include(b => b.Items).ThenInclude(i => i.Stages).ThenInclude(s => s.RecipeStage).ThenInclude(r => r!.Media)
            .AsSplitQuery()
            .SingleOrDefaultAsync(b => b.OwnerId == ownerId && b.Id == id, cancellationToken);
        if (batch is null)
        {
            return null;
        }

        var bakeRecordId = await GetBakeRecordIdAsync(id, cancellationToken);
        return ToDto(batch, bakeRecordId);
    }

    /// <inheritdoc />
    public async Task<BatchDto> PlanAsync(Guid ownerId, NewBatch batch, bool save, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var entity = new Batch
        {
            OwnerId = ownerId,
            Status = BatchStatus.Planned,
            Items = batch.Items.Select(ToItem).ToList(),
        };
        ApplyHeader(entity, batch);
        db.Batches.Add(entity);
        await db.SaveChangesAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"CALL sp_build_batch_plan({entity.Id})", cancellationToken);
        var stock = await CheckStockAsync(entity.Id, batch, cancellationToken);
        var planned = (await GetAsync(ownerId, entity.Id, cancellationToken))! with { Stock = stock };

        if (save)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"CALL sp_apply_batch_stock({entity.Id})", cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return planned;
        }

        await transaction.RollbackAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return AsPreview(planned);
    }

    /// <inheritdoc />
    public async Task<BatchDto?> ReplanAsync(Guid ownerId, Guid id, NewBatch batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var entity = await db.Batches.Include(b => b.Items)
            .SingleOrDefaultAsync(b => b.OwnerId == ownerId && b.Id == id, cancellationToken);
        if (entity is null)
        {
            return null;
        }

        ApplyHeader(entity, batch);
        db.BatchItems.RemoveRange(entity.Items);
        await db.SaveChangesAsync(cancellationToken);
        // What the batch took goes back first, so the stock check sees the stock without this batch.
        await db.StockMovements.Where(m => m.BatchId == id && m.MovementType == StockMovementType.BatchConsumption)
            .ExecuteDeleteAsync(cancellationToken);
        foreach (var item in batch.Items.Select(ToItem))
        {
            item.BatchId = id;
            db.BatchItems.Add(item);
        }

        await db.SaveChangesAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"CALL sp_build_batch_plan({id})", cancellationToken);
        var stock = await CheckStockAsync(id, batch, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"CALL sp_apply_batch_stock({id})", cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return (await GetAsync(ownerId, id, cancellationToken))! with { Stock = stock };
    }

    /// <inheritdoc />
    public async Task CancelAsync(Guid ownerId, Guid id, bool returnStock, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (returnStock)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"CALL sp_return_batch_stock({id})", cancellationToken);
        }

        await SetStatusAsync(ownerId, id, BatchStatus.Cancelled, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"CALL sp_schedule_equipment({ownerId})", cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(Guid ownerId, Guid id, bool returnStock, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await db.Batches.AsNoTracking().AnyAsync(b => b.OwnerId == ownerId && b.Id == id, cancellationToken))
        {
            return false;
        }

        if (returnStock)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"CALL sp_return_batch_stock({id})", cancellationToken);
        }

        // The ledger rows of the batch stay (batch_id becomes NULL), so the stock keeps its history.
        await db.Batches.Where(b => b.OwnerId == ownerId && b.Id == id).ExecuteDeleteAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"CALL sp_schedule_equipment({ownerId})", cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <inheritdoc />
    public async Task<BatchStatus?> GetStatusAsync(Guid ownerId, Guid id, CancellationToken cancellationToken) =>
        await db.Batches.AsNoTracking().Where(b => b.OwnerId == ownerId && b.Id == id)
            .Select(b => (BatchStatus?)b.Status).SingleOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public async Task SetStatusAsync(Guid ownerId, Guid id, BatchStatus status, CancellationToken cancellationToken)
    {
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        if (status is BatchStatus.Done or BatchStatus.Cancelled)
        {
            // A stage left running would keep its oven or mixer busy for the other batches.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE batch_stages s
                SET actual_end_at = greatest(now(), s.actual_start_at)
                FROM batch_items i
                JOIN batches b ON b.id = i.batch_id
                WHERE s.batch_item_id = i.id AND b.id = {id} AND b.owner_id = {ownerId} AND s.status = 'running'
                """, cancellationToken);
        }

        await db.Batches.Where(b => b.OwnerId == ownerId && b.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.Status, status).SetProperty(b => b.PausedAt, (DateTime?)null), cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task<BatchState?> GetStateAsync(Guid ownerId, Guid id, CancellationToken cancellationToken) =>
        await db.Batches.AsNoTracking().Where(b => b.OwnerId == ownerId && b.Id == id)
            .Select(b => new BatchState(b.Status, b.PausedAt != null)).SingleOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public Task PauseAsync(Guid id, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var utc = at.UtcDateTime;
        return db.Database.ExecuteSqlInterpolatedAsync($"CALL sp_pause_batch({id}, {utc})", cancellationToken);
    }

    /// <inheritdoc />
    public Task ResumeAsync(Guid id, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var utc = at.UtcDateTime;
        return db.Database.ExecuteSqlInterpolatedAsync($"CALL sp_resume_batch({id}, {utc})", cancellationToken);
    }

    /// <inheritdoc />
    public async Task<BatchCommentDto> AddCommentAsync(Guid batchId, string text, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var comment = new BatchComment { BatchId = batchId, Body = text, CreatedAt = at.UtcDateTime };
        db.BatchComments.Add(comment);
        await db.SaveChangesAsync(cancellationToken);
        return new BatchCommentDto(comment.Id, comment.Body, Utc(comment.CreatedAt));
    }

    /// <inheritdoc />
    public async Task<BatchCommentDto?> UpdateCommentAsync(
        Guid ownerId, Guid batchId, Guid commentId, string text, CancellationToken cancellationToken)
    {
        var comment = await db.BatchComments
            .SingleOrDefaultAsync(c => c.Id == commentId && c.BatchId == batchId && c.Batch.OwnerId == ownerId, cancellationToken);
        if (comment is null)
        {
            return null;
        }

        comment.Body = text;
        await db.SaveChangesAsync(cancellationToken);
        return new BatchCommentDto(comment.Id, comment.Body, Utc(comment.CreatedAt));
    }

    /// <inheritdoc />
    public async Task<bool> DeleteCommentAsync(Guid ownerId, Guid batchId, Guid commentId, CancellationToken cancellationToken) =>
        await db.BatchComments.Where(c => c.Id == commentId && c.BatchId == batchId && c.Batch.OwnerId == ownerId)
            .ExecuteDeleteAsync(cancellationToken) > 0;

    /// <inheritdoc />
    public async Task<Guid?> GetBakeRecordIdAsync(Guid batchId, CancellationToken cancellationToken) =>
        await db.BakeRecords.AsNoTracking().Where(r => r.BatchId == batchId).Select(r => (Guid?)r.Id)
            .SingleOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public Task RefreshStatisticsAsync(CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT fn_refresh_bake_statistics()", cancellationToken);

    /// <inheritdoc />
    public Task<StageState?> GetStageAsync(Guid ownerId, Guid batchId, Guid stageId, CancellationToken cancellationToken) =>
        db.BatchStages.AsNoTracking()
            .Where(s => s.Id == stageId && s.BatchItem.BatchId == batchId && s.BatchItem.Batch.OwnerId == ownerId)
            .Select(s => new StageState(s.Id, s.Status, s.BatchItem.Batch.Status, s.RecipeStageId, s.PlannedMinMinutes,
                s.PlannedMaxMinutes, s.BatchItem.Batch.PausedAt != null))
            .SingleOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public async Task StartStageAsync(Guid stageId, DateTimeOffset at, StageActionRequest action, CancellationToken cancellationToken)
    {
        var utc = at.UtcDateTime;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await SaveStageNotesAsync(stageId, action, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"CALL sp_start_batch_stage({stageId}, {utc}, false)", cancellationToken);
        var batchId = await db.BatchStages.Where(s => s.Id == stageId).Select(s => s.BatchItem.BatchId).SingleAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"CALL sp_start_batch({batchId}, {utc})", cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task CompleteStageAsync(Guid stageId, DateTimeOffset at, StageActionRequest action, CancellationToken cancellationToken)
    {
        var utc = at.UtcDateTime;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await SaveStageNotesAsync(stageId, action, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"CALL sp_complete_batch_stage({stageId}, {utc}, false)", cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CompletedBatch>> AdvanceAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var utc = now.UtcDateTime;
        return await db.Database
            .SqlQuery<CompletedBatch>($"""
                SELECT batch_id AS "BatchId", owner_id AS "OwnerId", bake_record_id AS "BakeRecordId"
                FROM fn_advance_batches({utc})
                """)
            .ToListAsync(cancellationToken);
    }

    private Task SaveStageNotesAsync(Guid stageId, StageActionRequest action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        return action.ActualTemperatureC is null && action.Note is null
            ? Task.CompletedTask
            : db.BatchStages.Where(s => s.Id == stageId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.ActualTemperatureC, x => action.ActualTemperatureC ?? x.ActualTemperatureC)
                .SetProperty(x => x.Note, x => action.Note ?? x.Note), cancellationToken);
    }

    /// <inheritdoc />
    public Task SkipStageAsync(Guid stageId, DateTimeOffset at, StageActionRequest action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        var utc = at.UtcDateTime;
        return db.Database.ExecuteSqlInterpolatedAsync($"CALL sp_skip_batch_stage({stageId}, {utc}, {action.Note})", cancellationToken);
    }

    /// <inheritdoc />
    public Task ExtendStageAsync(Guid stageId, int minutes, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlInterpolatedAsync($"CALL sp_extend_batch_stage({stageId}, {minutes})", cancellationToken);

    /// <inheritdoc />
    public async Task ChangeStageDurationsAsync(Guid stageId, int minMinutes, int maxMinutes, bool overridden, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var ownerId = await db.BatchStages.AsNoTracking().Where(s => s.Id == stageId)
            .Select(s => s.BatchItem.Batch.OwnerId).SingleAsync(cancellationToken);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE batch_stages
            SET planned_min_minutes = {minMinutes},
                planned_max_minutes = {maxMinutes},
                planned_end_min_at  = planned_start_at + make_interval(mins => {minMinutes} + extended_minutes),
                planned_end_max_at  = planned_start_at + make_interval(mins => {maxMinutes} + extended_minutes),
                is_overridden       = {overridden}
            WHERE id = {stageId}
            """, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"CALL sp_schedule_equipment({ownerId})", cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<(int Min, int Max)?> GetRecipeStageDurationsAsync(Guid recipeStageId, CancellationToken cancellationToken)
    {
        var stage = await db.RecipeStages.AsNoTracking().Where(s => s.Id == recipeStageId)
            .Select(s => new { s.MinDurationMinutes, s.MaxDurationMinutes }).SingleOrDefaultAsync(cancellationToken);
        return stage is null ? null : (stage.MinDurationMinutes, stage.MaxDurationMinutes);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<KneadingItem>?> GetKneadingItemsAsync(Guid ownerId, Guid batchId, CancellationToken cancellationToken)
    {
        if (!await db.Batches.AsNoTracking().AnyAsync(b => b.OwnerId == ownerId && b.Id == batchId, cancellationToken))
        {
            return null;
        }

        return await db.BatchItems.AsNoTracking().Where(i => i.BatchId == batchId).OrderBy(i => i.SortOrder)
            .Select(i => new KneadingItem(i.Id, i.RecipeId, i.Recipe.Title, i.Loaves, i.KneadingCycles))
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<Guid, ProductionFigures>> GetKneadingFiguresAsync(Guid batchId, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<KneadingFiguresRow>($"""
            SELECT recipe_id AS "RecipeId", dough_weight_g AS "DoughWeightG", kneading_cycles AS "KneadingCycles",
                   coalesce(starter_amount_g, 0) AS "StarterAmountG"
            FROM fn_batch_kneading_figures({batchId})
            """).ToDictionaryAsync(r => r.RecipeId, r => new ProductionFigures(r.DoughWeightG, r.KneadingCycles, r.StarterAmountG),
            cancellationToken);

    private async Task<BatchStockDto?> CheckStockAsync(Guid batchId, NewBatch batch, CancellationToken cancellationToken)
    {
        var rows = await db.Database.SqlQuery<BatchStockRow>($"""
            SELECT ingredient_id AS "IngredientId", name AS "Name", unit_code AS "UnitCode", needed_full AS "NeededFull",
                   needed AS "Needed", available AS "Available"
            FROM fn_batch_stock_check({batchId})
            """).ToListAsync(cancellationToken);
        return BatchStockPlanner.Evaluate(rows, batch.Items.Count == 1 ? batch.Items[0].Loaves : null);
    }

    private static void ApplyHeader(Batch entity, NewBatch batch)
    {
        entity.IngredientScale = batch.IngredientScale;
        entity.Name = batch.Name;
        entity.Source = batch.Source;
        entity.PlannedStartAt = batch.PlannedStartAt.UtcDateTime;
        entity.PriceDate = batch.PriceDate;
        entity.Currency = batch.Currency;
        entity.Notes = batch.Notes;
    }

    private static BatchItem ToItem(BatchItemRequest item, int index) => new()
    {
        RecipeId = item.RecipeId,
        Loaves = item.Loaves,
        StarterId = item.StarterId,
        StarterReminderMinutes = item.StarterReminderMinutes,
        SortOrder = index + 1,
    };

    private static BatchDto ToDto(Batch b, Guid? bakeRecordId) => new(
        b.Id, b.Name, b.Status, b.Source, Utc(b.PlannedStartAt), Utc(b.PlannedReadyFrom), Utc(b.PlannedReadyTo),
        Utc(b.ActualStartAt), Utc(b.CompletedAt), b.PriceDate, b.TotalCost, b.Currency.Trim(), b.Notes,
        b.Items.OrderBy(i => i.SortOrder).Select(i => new BatchItemDto(i.Id, i.RecipeId, i.Recipe.Title, i.Loaves, i.StarterId,
            i.StarterAmountG, i.KneadingCycles, i.StarterReminderMinutes, i.SortOrder,
            i.Stages.OrderBy(s => s.SortOrder).Select(s => new BatchStageDto(s.Id, s.SortOrder, s.Name, s.StageTypeCode,
                s.PlannedMinMinutes, s.PlannedMaxMinutes, Utc(s.PlannedStartAt), Utc(s.PlannedEndMinAt), Utc(s.PlannedEndMaxAt),
                Utc(s.ActualStartAt), Utc(s.ActualEndAt), s.Status, s.ExtendedMinutes, s.IsOverridden, s.ActualTemperatureC,
                s.Note, s.StepNo, s.EquipmentId, s.Equipment?.Name, s.LoadNo, s.LoadCount, s.Loaves, s.DoughWeightG,
                Utc(s.PreheatStartAt), s.RecipeStage?.Instructions, s.RecipeStage?.TemperatureC,
                s.RecipeStage?.Media.OrderBy(m => m.CreatedAt).ThenBy(m => m.Id)
                    .Select(m => StageMediaDto.From(m.Id, m.ContentType, m.Caption, Utc(m.CreatedAt))).ToList() ?? [],
                s.RecipeStageId, s.PausedSeconds)).ToList())).ToList(),
        bakeRecordId, b.IngredientScale, null, Utc(b.PausedAt),
        b.Comments.OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).Select(c => new BatchCommentDto(c.Id, c.Body, Utc(c.CreatedAt))).ToList());

    /// <summary>A preview is not stored: its ids are cleared so that they cannot be used.</summary>
    private static BatchDto AsPreview(BatchDto planned) => planned with
    {
        Id = Guid.Empty,
        Items = planned.Items.Select(i => i with
        {
            Id = Guid.Empty,
            Stages = i.Stages.Select(s => s with { Id = Guid.Empty }).ToList(),
        }).ToList(),
    };

    internal static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    internal static DateTimeOffset? Utc(DateTime? value) => value is { } v ? Utc(v) : null;

    private sealed class KneadingFiguresRow
    {
        public Guid RecipeId { get; set; }

        public decimal DoughWeightG { get; set; }

        public int? KneadingCycles { get; set; }

        public decimal StarterAmountG { get; set; }
    }
}

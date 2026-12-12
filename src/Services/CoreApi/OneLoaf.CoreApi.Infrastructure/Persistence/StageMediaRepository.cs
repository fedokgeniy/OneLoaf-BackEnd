using Microsoft.EntityFrameworkCore;
using OneLoaf.CoreApi.Application.Recipes;
using OneLoaf.Domain.Entities;
using OneLoaf.Infrastructure.Persistence;

namespace OneLoaf.CoreApi.Infrastructure.Persistence;

/// <summary>EF Core implementation of <see cref="IStageMediaRepository"/>.</summary>
public sealed class StageMediaRepository(OneLoafDbContext db) : IStageMediaRepository
{
    /// <inheritdoc />
    public async Task<int?> CountAsync(Guid ownerId, Guid recipeStageId, CancellationToken cancellationToken)
    {
        var stage = await db.RecipeStages.AsNoTracking()
            .Where(s => s.Id == recipeStageId && s.Recipe.OwnerId == ownerId)
            .Select(s => new { Count = s.Media.Count })
            .FirstOrDefaultAsync(cancellationToken);
        return stage?.Count;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<StageMediaRow>> ListAsync(Guid ownerId, Guid recipeStageId, CancellationToken cancellationToken)
    {
        var rows = await Owned(ownerId).Where(m => m.RecipeStageId == recipeStageId)
            .OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).ToListAsync(cancellationToken);
        return rows.Select(ToRow).ToList();
    }

    /// <inheritdoc />
    public async Task<StageMediaRow?> GetAsync(Guid ownerId, Guid mediaId, CancellationToken cancellationToken)
    {
        var row = await Owned(ownerId).FirstOrDefaultAsync(m => m.Id == mediaId, cancellationToken);
        return row is null ? null : ToRow(row);
    }

    /// <inheritdoc />
    public async Task<StageMediaRow?> FindAsync(Guid mediaId, CancellationToken cancellationToken)
    {
        var row = await db.RecipeStageMedia.AsNoTracking().FirstOrDefaultAsync(m => m.Id == mediaId, cancellationToken);
        return row is null ? null : ToRow(row);
    }

    /// <inheritdoc />
    public async Task<StageMediaRow> AddAsync(
        Guid recipeStageId, Guid mediaId, string storageKey, string contentType, string? caption, CancellationToken cancellationToken)
    {
        db.RecipeStageMedia.Add(new RecipeStageMedia
        {
            Id = mediaId,
            RecipeStageId = recipeStageId,
            StorageKey = storageKey,
            ContentType = contentType,
            Caption = caption,
        });
        await db.SaveChangesAsync(cancellationToken);
        var createdAt = await db.RecipeStageMedia.AsNoTracking().Where(m => m.Id == mediaId).Select(m => m.CreatedAt).SingleAsync(cancellationToken);
        return new StageMediaRow(mediaId, storageKey, contentType, caption, Utc(createdAt));
    }

    /// <inheritdoc />
    public Task DeleteAsync(Guid mediaId, CancellationToken cancellationToken) =>
        db.RecipeStageMedia.Where(m => m.Id == mediaId).ExecuteDeleteAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> StorageKeysAsync(
        Guid ownerId, Guid recipeId, IReadOnlyCollection<Guid>? keptStageIds, CancellationToken cancellationToken)
    {
        var rows = Owned(ownerId).Where(m => m.RecipeStage.RecipeId == recipeId);
        if (keptStageIds is not null)
        {
            rows = rows.Where(m => !keptStageIds.Contains(m.RecipeStageId));
        }

        return await rows.Select(m => m.StorageKey).ToListAsync(cancellationToken);
    }

    private IQueryable<RecipeStageMedia> Owned(Guid ownerId) =>
        db.RecipeStageMedia.AsNoTracking().Where(m => m.RecipeStage.Recipe.OwnerId == ownerId);

    private static StageMediaRow ToRow(RecipeStageMedia m) => new(m.Id, m.StorageKey, m.ContentType, m.Caption, Utc(m.CreatedAt));

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}

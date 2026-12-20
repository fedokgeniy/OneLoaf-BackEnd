using Microsoft.EntityFrameworkCore;
using OneLoaf.CoreApi.Application.Admin;
using OneLoaf.CoreApi.Application.Common;
using OneLoaf.Domain;
using OneLoaf.Infrastructure.Persistence;

namespace OneLoaf.CoreApi.Infrastructure.Persistence;

/// <summary>EF Core implementation of <see cref="IAdminRepository"/>.</summary>
public sealed class AdminRepository(OneLoafDbContext db) : IAdminRepository
{
    private const string DeletedEmailPattern = "%@ANONYMIZED.INVALID";

    private IQueryable<Domain.Entities.User> Accounts =>
        db.Users.Where(u => !EF.Functions.Like(u.NormalizedEmail, DeletedEmailPattern));

    /// <inheritdoc />
    public async Task<AdminOverviewDto> GetOverviewAsync(DateTimeOffset newSince, CancellationToken cancellationToken)
    {
        var since = newSince.UtcDateTime;
        return new AdminOverviewDto(
            await Accounts.CountAsync(cancellationToken),
            await Accounts.CountAsync(u => u.CreatedAt >= since, cancellationToken),
            await Accounts.CountAsync(u => u.BlockedAt != null, cancellationToken),
            await db.Recipes.CountAsync(cancellationToken),
            await db.PublishedRecipes.CountAsync(p => p.Status == PublicationStatus.Published, cancellationToken),
            await db.Batches.CountAsync(cancellationToken),
            await db.ContentReports.CountAsync(r => r.Status == ReportStatus.Open, cancellationToken));
    }

    /// <inheritdoc />
    public async Task<PagedResult<AdminUserDto>> ListUsersAsync(AdminListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var users = Accounts.AsNoTracking();
        if (Pattern(query.Search) is { } pattern)
        {
            users = users.Where(u => EF.Functions.ILike(u.Email, pattern) || EF.Functions.ILike(u.DisplayName, pattern));
        }

        var total = await users.CountAsync(cancellationToken);
        var items = await users
            .OrderByDescending(u => u.CreatedAt).ThenBy(u => u.Id)
            .Skip(Paging.Skip(query.Page, query.PageSize)).Take(query.PageSize)
            .Select(u => new { u.Id, u.Email, u.DisplayName, u.Role, u.CreatedAt, u.LastLoginAt, u.BlockedAt })
            .ToListAsync(cancellationToken);
        return new PagedResult<AdminUserDto>(
            items.Select(u => new AdminUserDto(u.Id, u.Email, u.DisplayName, u.Role, Utc(u.CreatedAt), Utc(u.LastLoginAt), Utc(u.BlockedAt))).ToList(),
            query.Page, query.PageSize, total);
    }

    /// <inheritdoc />
    public Task<AdminUserState?> GetUserStateAsync(Guid userId, CancellationToken cancellationToken) =>
        Accounts.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new AdminUserState(u.Role, u.BlockedAt != null))
            .SingleOrDefaultAsync(cancellationToken);

    /// <inheritdoc />
    public Task<int> CountOtherActiveAdminsAsync(Guid userId, CancellationToken cancellationToken) =>
        Accounts.CountAsync(u => u.Id != userId && u.Role == UserRole.Admin && u.BlockedAt == null, cancellationToken);

    /// <inheritdoc />
    public async Task SetBlockedAsync(Guid userId, DateTimeOffset? blockedAt, CancellationToken cancellationToken)
    {
        var at = blockedAt?.UtcDateTime;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.BlockedAt, at), cancellationToken);
        if (at is not null)
        {
            await db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, at), cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task SetRoleAsync(Guid userId, UserRole role, CancellationToken cancellationToken) =>
        db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, role), cancellationToken);

    /// <inheritdoc />
    public Task AnonymizeAsync(Guid userId, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlInterpolatedAsync($"CALL sp_anonymize_user({userId})", cancellationToken);

    /// <inheritdoc />
    public async Task<PagedResult<AdminPublicationDto>> ListPublicationsAsync(AdminListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var publications = db.PublishedRecipes.AsNoTracking();
        if (Pattern(query.Search) is { } pattern)
        {
            publications = publications.Where(p => EF.Functions.ILike(p.Title, pattern) || EF.Functions.ILike(p.Author.DisplayName, pattern));
        }

        var total = await publications.CountAsync(cancellationToken);
        var items = await publications
            .OrderByDescending(p => p.PublishedAt).ThenBy(p => p.Id)
            .Skip(Paging.Skip(query.Page, query.PageSize)).Take(query.PageSize)
            .Select(p => new
            {
                p.Id,
                p.Title,
                AuthorName = p.Author.DisplayName,
                p.Status,
                p.PublishedAt,
                CommentCount = p.Comments.Count(c => !c.IsRemoved),
                p.RemovedReason,
            })
            .ToListAsync(cancellationToken);
        return new PagedResult<AdminPublicationDto>(
            items.Select(p => new AdminPublicationDto(p.Id, p.Title, p.AuthorName, p.Status, Utc(p.PublishedAt), p.CommentCount, p.RemovedReason)).ToList(),
            query.Page, query.PageSize, total);
    }

    /// <inheritdoc />
    public async Task<PagedResult<AdminCommentDto>> ListCommentsAsync(AdminListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var comments = db.RecipeComments.AsNoTracking().Where(c => !c.IsRemoved);
        if (Pattern(query.Search) is { } pattern)
        {
            comments = comments.Where(c => EF.Functions.ILike(c.Body, pattern) || EF.Functions.ILike(c.Author.DisplayName, pattern));
        }

        var total = await comments.CountAsync(cancellationToken);
        var items = await comments
            .OrderByDescending(c => c.CreatedAt).ThenBy(c => c.Id)
            .Skip(Paging.Skip(query.Page, query.PageSize)).Take(query.PageSize)
            .Select(c => new { c.Id, c.PublishedRecipeId, c.PublishedRecipe.Title, AuthorName = c.Author.DisplayName, c.Body, c.CreatedAt })
            .ToListAsync(cancellationToken);
        return new PagedResult<AdminCommentDto>(
            items.Select(c => new AdminCommentDto(c.Id, c.PublishedRecipeId, c.Title, c.AuthorName, c.Body, Utc(c.CreatedAt))).ToList(),
            query.Page, query.PageSize, total);
    }

    /// <inheritdoc />
    public async Task<bool> RemoveCommentAsync(Guid commentId, CancellationToken cancellationToken) =>
        await db.RecipeComments.Where(c => c.Id == commentId && !c.IsRemoved)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.IsRemoved, true), cancellationToken) > 0;

    private static string? Pattern(string? search)
    {
        var text = search?.Trim();
        return string.IsNullOrEmpty(text)
            ? null
            : "%" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal)
                .Replace("_", "\\_", StringComparison.Ordinal) + "%";
    }

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static DateTimeOffset? Utc(DateTime? value) => value is { } v ? Utc(v) : null;
}

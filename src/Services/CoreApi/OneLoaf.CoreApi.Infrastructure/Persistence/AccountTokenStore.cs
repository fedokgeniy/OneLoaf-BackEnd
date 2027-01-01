using Microsoft.EntityFrameworkCore;
using OneLoaf.CoreApi.Application.Auth;
using OneLoaf.Domain;
using OneLoaf.Domain.Entities;
using OneLoaf.Infrastructure.Persistence;

namespace OneLoaf.CoreApi.Infrastructure.Persistence;

/// <summary>EF Core implementation of <see cref="IAccountTokenStore"/>.</summary>
public sealed class AccountTokenStore(OneLoafDbContext db) : IAccountTokenStore
{
    /// <inheritdoc />
    public async Task ReplaceAsync(Guid userId, AccountTokenPurpose purpose, string tokenHash, DateTimeOffset expiresAt,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.AccountTokens.Where(t => t.UserId == userId && t.Purpose == purpose && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now.UtcDateTime), cancellationToken);
        db.AccountTokens.Add(new AccountToken
        {
            UserId = userId,
            Purpose = purpose,
            TokenHash = tokenHash,
            ExpiresAt = expiresAt.UtcDateTime,
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
    }

    /// <inheritdoc />
    public async Task<Guid?> ConsumeAsync(string tokenHash, AccountTokenPurpose purpose, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var at = now.UtcDateTime;
        var used = await db.AccountTokens
            .Where(t => t.TokenHash == tokenHash && t.Purpose == purpose && t.UsedAt == null && t.ExpiresAt > at)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, at), cancellationToken);
        if (used == 0)
        {
            return null;
        }

        return await db.AccountTokens.AsNoTracking().Where(t => t.TokenHash == tokenHash)
            .Select(t => (Guid?)t.UserId).SingleOrDefaultAsync(cancellationToken);
    }
}

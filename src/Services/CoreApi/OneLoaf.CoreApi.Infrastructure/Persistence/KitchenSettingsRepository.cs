using Microsoft.EntityFrameworkCore;
using OneLoaf.CoreApi.Application.Kitchen;
using OneLoaf.Domain;
using OneLoaf.Domain.Entities;
using OneLoaf.Infrastructure.Persistence;

namespace OneLoaf.CoreApi.Infrastructure.Persistence;

/// <summary>EF Core implementation of <see cref="IKitchenSettingsRepository"/>.</summary>
public sealed class KitchenSettingsRepository(OneLoafDbContext db) : IKitchenSettingsRepository
{
    /// <inheritdoc />
    public async Task<KitchenSettingsDto?> GetAsync(Guid ownerId, CancellationToken cancellationToken)
    {
        var settings = await db.KitchenSettings.AsNoTracking().SingleOrDefaultAsync(k => k.UserId == ownerId, cancellationToken);
        if (settings is null)
        {
            return null;
        }

        var equipment = await db.KitchenEquipment.AsNoTracking().Where(e => e.OwnerId == ownerId)
            .OrderBy(e => e.SortOrder).ThenBy(e => e.Id).ToListAsync(cancellationToken);
        return new KitchenSettingsDto(
            [.. equipment.Where(e => e.Kind == EquipmentKind.Oven)
                .Select(e => new OvenDto(e.Id, e.Name, e.CapacityLoaves, e.PowerKw, e.PreheatMinutes))],
            [.. equipment.Where(e => e.Kind == EquipmentKind.Mixer)
                .Select(e => new MixerDto(e.Id, e.Name, e.BowlCapacityKg ?? 0m))],
            settings.ElectricityTariffPerKwh, settings.PackagingCostPerLoaf, settings.LossRatePercent, settings.LaborRatePerHour,
            settings.Currency, settings.TimeZone, new DateTimeOffset(settings.UpdatedAt, TimeSpan.Zero));
    }

    /// <inheritdoc />
    public async Task<bool> UpdateAsync(Guid ownerId, KitchenSettingsRequest settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var updated = await db.KitchenSettings.Where(k => k.UserId == ownerId).ExecuteUpdateAsync(s => s
            .SetProperty(k => k.ElectricityTariffPerKwh, settings.ElectricityTariffPerKwh)
            .SetProperty(k => k.PackagingCostPerLoaf, settings.PackagingCostPerLoaf)
            .SetProperty(k => k.LossRatePercent, settings.LossRatePercent)
            .SetProperty(k => k.LaborRatePerHour, settings.LaborRatePerHour)
            .SetProperty(k => k.Currency, settings.Currency)
            .SetProperty(k => k.TimeZone, settings.TimeZone), cancellationToken);
        if (updated == 0)
        {
            return false;
        }

        var existing = await db.KitchenEquipment.Where(e => e.OwnerId == ownerId).ToListAsync(cancellationToken);
        var kept = new HashSet<Guid>();
        var order = 0;
        foreach (var oven in settings.Ovens ?? [])
        {
            var row = Find(existing, kept, ownerId, oven.Id, EquipmentKind.Oven);
            row.Name = oven.Name.Trim();
            row.SortOrder = ++order;
            row.CapacityLoaves = oven.CapacityLoaves;
            row.PowerKw = oven.PowerKw;
            row.PreheatMinutes = oven.PreheatMinutes;
        }

        order = 0;
        foreach (var mixer in settings.Mixers ?? [])
        {
            var row = Find(existing, kept, ownerId, mixer.Id, EquipmentKind.Mixer);
            row.Name = mixer.Name.Trim();
            row.SortOrder = ++order;
            row.BowlCapacityKg = mixer.BowlCapacityKg;
        }

        db.KitchenEquipment.RemoveRange(existing.Where(e => !kept.Contains(e.Id)));
        db.ChangeTracker.DetectChanges();
        var equipmentChanged = db.ChangeTracker.Entries<KitchenEquipment>().Any(e => e.State != EntityState.Unchanged);
        await db.SaveChangesAsync(cancellationToken);
        if (equipmentChanged)
        {
            // Rebuilding a plan drops the durations the baker changed in it, so it is done only for new equipment.
            await db.Database.ExecuteSqlInterpolatedAsync($"CALL sp_replan_planned_batches({ownerId})", cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return true;
    }

    private KitchenEquipment Find(List<KitchenEquipment> existing, HashSet<Guid> kept, Guid ownerId, Guid? id, EquipmentKind kind)
    {
        var row = id is { } known ? existing.Find(e => e.Id == known && e.Kind == kind && !kept.Contains(e.Id)) : null;
        if (row is null)
        {
            row = new KitchenEquipment { Id = Guid.NewGuid(), OwnerId = ownerId, Kind = kind };
            db.KitchenEquipment.Add(row);
        }

        kept.Add(row.Id);
        return row;
    }
}

using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Food;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

internal sealed class FoodSettingsRepository(LocalDbContext db, IIdGenerator ids, IClock clock) : IFoodSettingsRepository
{
    internal const string Key = "food";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<FoodSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var staged = db.BusinessSettings.Local.Where(s => s.TenantId == tenantId && s.Key == Key).MaxBy(s => s.Version);
        var rows = await db.BusinessSettings.AsNoTracking().Where(s => s.TenantId == tenantId && s.Key == Key).ToListAsync(cancellationToken);
        var current = staged ?? rows.Where(r => r.EffectiveFrom <= now).MaxBy(r => r.Version);
        return current is null
            ? FoodSettings.Default
            : JsonSerializer.Deserialize<FoodSettings>(current.Value, Json) ?? throw new InvalidOperationException("Corrupt food settings.");
    }

    public async Task SaveAsync(Guid tenantId, FoodSettings settings, Guid? changedBy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var saved = await db.BusinessSettings.AsNoTracking()
            .Where(s => s.TenantId == tenantId && s.Key == Key)
            .Select(s => (int?)s.Version)
            .MaxAsync(cancellationToken) ?? 0;
        var staged = db.BusinessSettings.Local.Where(s => s.TenantId == tenantId && s.Key == Key).Select(s => s.Version).DefaultIfEmpty(0).Max();
        var now = clock.UtcNow;
        db.BusinessSettings.Add(new BusinessSettingRecord
        {
            Id = ids.NewId(),
            TenantId = tenantId,
            Key = Key,
            Value = JsonSerializer.Serialize(settings, Json),
            Version = Math.Max(saved, staged) + 1,
            EffectiveFrom = now,
            CreatedAt = now,
            CreatedBy = changedBy,
        });
    }
}

internal sealed class MenuAvailabilityRepository(LocalDbContext db) : IMenuAvailabilityRepository
{
    public async Task<MenuAvailability?> GetAsync(Guid branchId, Guid productId, CancellationToken cancellationToken = default) =>
        db.MenuAvailability.Local.FirstOrDefault(a => a.BranchId == branchId && a.ProductId == productId)
        ?? await db.MenuAvailability.FirstOrDefaultAsync(a => a.BranchId == branchId && a.ProductId == productId, cancellationToken);

    public async Task<IReadOnlySet<Guid>> ListSoldOutAsync(Guid branchId, CancellationToken cancellationToken = default) =>
        (await db.MenuAvailability.AsNoTracking().Where(a => a.BranchId == branchId && !a.Available).Select(a => a.ProductId)
            .ToListAsync(cancellationToken)).ToHashSet();

    public void Add(MenuAvailability availability) => db.MenuAvailability.Add(availability);
}

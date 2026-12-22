using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

internal sealed class BusinessSettingsStore(LocalDbContext db, IIdGenerator ids, IClock clock) : IBusinessSettingsStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<T?> GetAsync<T>(Guid tenantId, string key, CancellationToken cancellationToken = default)
        where T : class
    {
        var now = clock.UtcNow;
        var current = db.BusinessSettings.Local.Where(s => s.TenantId == tenantId && s.Key == key).MaxBy(s => s.Version)
                      ?? (await db.BusinessSettings.AsNoTracking().Where(s => s.TenantId == tenantId && s.Key == key).ToListAsync(cancellationToken))
                      .Where(r => r.EffectiveFrom <= now).MaxBy(r => r.Version);
        return current is null
            ? null
            : JsonSerializer.Deserialize<T>(current.Value, Json) ?? throw new InvalidOperationException($"Corrupt setting {key}.");
    }

    public async Task SaveAsync<T>(Guid tenantId, string key, T value, Guid? changedBy, CancellationToken cancellationToken = default)
        where T : class
    {
        var saved = await db.BusinessSettings.AsNoTracking().Where(s => s.TenantId == tenantId && s.Key == key)
            .Select(s => (int?)s.Version).MaxAsync(cancellationToken) ?? 0;
        var staged = db.BusinessSettings.Local.Where(s => s.TenantId == tenantId && s.Key == key).Select(s => s.Version).DefaultIfEmpty(0).Max();
        var now = clock.UtcNow;
        db.BusinessSettings.Add(new BusinessSettingRecord
        {
            Id = ids.NewId(),
            TenantId = tenantId,
            Key = key,
            Value = JsonSerializer.Serialize(value, Json),
            Version = Math.Max(saved, staged) + 1,
            EffectiveFrom = now,
            CreatedAt = now,
            CreatedBy = changedBy,
        });
    }
}

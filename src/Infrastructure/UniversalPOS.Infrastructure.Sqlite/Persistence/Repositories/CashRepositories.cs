using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

internal sealed class CashRepository(LocalDbContext db) : ICashRepository
{
    public async Task<CashSession?> GetOpenAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        db.CashSessions.Local.FirstOrDefault(s => s.DeviceId == deviceId && s.Status == CashSessionStatus.Open)
        ?? await db.CashSessions.FirstOrDefaultAsync(s => s.DeviceId == deviceId && s.Status == CashSessionStatus.Open, cancellationToken);

    public async Task<CashSession?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.CashSessions.Local.FirstOrDefault(s => s.Id == id) ?? await db.CashSessions.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

    public async Task<IReadOnlyList<CashSession>> ListUnreportedAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        await db.CashSessions.Where(s => s.DeviceId == deviceId && s.Status == CashSessionStatus.Closed && s.ZReadingId == null)
            .OrderBy(s => s.Number).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<CashSession>> ListAsync(Guid deviceId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default) =>
        await db.CashSessions.AsNoTracking().Where(s => s.DeviceId == deviceId && s.OpenedAt >= fromUtc && s.OpenedAt < toUtc)
            .OrderByDescending(s => s.Number).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<CashMovement>> ListMovementsAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sessionIds);
        var saved = await db.CashMovements.AsNoTracking().Where(m => sessionIds.Contains(m.SessionId)).ToListAsync(cancellationToken);
        var staged = db.CashMovements.Local.Where(m => sessionIds.Contains(m.SessionId) && saved.All(s => s.Id != m.Id));
        return saved.Concat(staged).OrderBy(m => m.OccurredAt).ThenBy(m => m.Id).ToList();
    }

    public async Task<CashMovement?> GetMovementAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.CashMovements.Local.FirstOrDefault(m => m.Id == id) ?? await db.CashMovements.FirstOrDefaultAsync(m => m.Id == id, cancellationToken);

    public async Task<IReadOnlyList<CashMovement>> ListExpenseOutsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default) =>
        await db.CashMovements.AsNoTracking()
            .Where(m => m.BranchId == branchId && m.Reason == CashReason.Expense && m.Kind == CashMovementKind.CashOut && m.OccurredAt >= fromUtc
                        && m.OccurredAt < toUtc)
            .OrderBy(m => m.OccurredAt).ToListAsync(cancellationToken);

    public void Add(CashSession session) => db.CashSessions.Add(session);

    public void Add(CashMovement movement) => db.CashMovements.Add(movement);
}

internal sealed class ReadingRepository(LocalDbContext db) : IReadingRepository
{
    public async Task<Reading?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        await db.Readings.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, cancellationToken);

    public async Task<Reading?> GetLastZAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        await db.Readings.AsNoTracking().Where(r => r.DeviceId == deviceId && r.Type == ReadingType.Z).OrderByDescending(r => r.ZCounter)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<Reading?> GetForSessionAsync(Guid sessionId, CancellationToken cancellationToken = default) =>
        await db.Readings.AsNoTracking().FirstOrDefaultAsync(r => r.SessionId == sessionId, cancellationToken);

    public async Task<IReadOnlyList<Reading>> ListAsync(Guid deviceId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default) =>
        await db.Readings.AsNoTracking().Where(r => r.DeviceId == deviceId && r.CreatedAt >= fromUtc && r.CreatedAt < toUtc)
            .OrderByDescending(r => r.CreatedAt).ToListAsync(cancellationToken);

    public void Add(Reading reading) => db.Readings.Add(reading);
}

internal sealed class CashSettingsRepository(LocalDbContext db, IIdGenerator ids, IClock clock) : ICashSettingsRepository
{
    internal const string Key = "cash";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<CashSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var staged = db.BusinessSettings.Local.Where(s => s.TenantId == tenantId && s.Key == Key).MaxBy(s => s.Version);
        var rows = await db.BusinessSettings.AsNoTracking().Where(s => s.TenantId == tenantId && s.Key == Key).ToListAsync(cancellationToken);
        var current = staged ?? rows.Where(r => r.EffectiveFrom <= now).MaxBy(r => r.Version);
        return current is null
            ? CashSettings.Default
            : JsonSerializer.Deserialize<CashSettings>(current.Value, Json) ?? throw new InvalidOperationException("Corrupt cash settings.");
    }

    public async Task SaveAsync(Guid tenantId, CashSettings settings, Guid? changedBy, CancellationToken cancellationToken = default)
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

using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.EServices;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

internal sealed class ServiceTransactionRepository(LocalDbContext db) : IServiceTransactionRepository
{
    public async Task<ServiceTransaction?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.ServiceTransactions.Local.FirstOrDefault(t => t.Id == id)
        ?? await db.ServiceTransactions.FirstOrDefaultAsync(t => t.Id == id, cancellationToken);

    public async Task<IReadOnlyList<ServiceTransaction>> ListAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        // DateTimeOffset is stored as sortable UTC text, so the range compares in SQL.
        var rows = await db.ServiceTransactions.AsNoTracking()
            .Where(t => t.BranchId == branchId && t.OccurredAt >= fromUtc && t.OccurredAt < toUtc)
            .ToListAsync(cancellationToken);
        return rows.OrderByDescending(t => t.OccurredAt).ToList();
    }

    public void Add(ServiceTransaction transaction) => db.ServiceTransactions.Add(transaction);
}

internal sealed class ServiceWalletRepository(LocalDbContext db) : IServiceWalletRepository
{
    public async Task<ServiceWallet?> GetAsync(Guid branchId, string code, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);
        var upper = code.Trim().ToUpperInvariant();
        return db.ServiceWallets.Local.FirstOrDefault(w => w.BranchId == branchId && w.Code == upper)
               ?? await db.ServiceWallets.FirstOrDefaultAsync(w => w.BranchId == branchId && w.Code == upper, cancellationToken);
    }

    public async Task<IReadOnlyList<ServiceWallet>> ListAsync(Guid branchId, CancellationToken cancellationToken = default) =>
        await db.ServiceWallets.AsNoTracking().Where(w => w.BranchId == branchId).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ServiceWalletEntry>> ListEntriesAsync(Guid walletId, int take, CancellationToken cancellationToken = default)
    {
        var rows = await db.ServiceWalletEntries.AsNoTracking().Where(e => e.WalletId == walletId)
            .OrderByDescending(e => e.OccurredAt).Take(Math.Clamp(take, 1, 1000)).ToListAsync(cancellationToken);
        return rows;
    }

    public void Add(ServiceWallet wallet) => db.ServiceWallets.Add(wallet);

    public void Add(ServiceWalletEntry entry) => db.ServiceWalletEntries.Add(entry);
}

internal sealed class ServiceSettingsRepository(LocalDbContext db, IIdGenerator ids, IClock clock) : IServiceSettingsRepository
{
    internal const string Key = "services";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ServiceSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var staged = db.BusinessSettings.Local.Where(s => s.TenantId == tenantId && s.Key == Key).MaxBy(s => s.Version);
        var rows = await db.BusinessSettings.AsNoTracking().Where(s => s.TenantId == tenantId && s.Key == Key).ToListAsync(cancellationToken);
        var current = staged ?? rows.Where(r => r.EffectiveFrom <= now).MaxBy(r => r.Version);
        return current is null
            ? ServiceSettings.Default
            : JsonSerializer.Deserialize<ServiceSettings>(current.Value, Json) ?? throw new InvalidOperationException("Corrupt services settings.");
    }

    public async Task SaveAsync(Guid tenantId, ServiceSettings settings, Guid? changedBy, CancellationToken cancellationToken = default)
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

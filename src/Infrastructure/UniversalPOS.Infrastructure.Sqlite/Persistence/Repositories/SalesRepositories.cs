using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Sales;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

internal sealed class SaleRepository(LocalDbContext db) : ISaleRepository
{
    public async Task<Sale?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.Sales.Local.FirstOrDefault(s => s.Id == id) ?? await db.Sales.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

    public async Task<IReadOnlyList<SaleVoid>> ListVoidsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var result = new List<SaleVoid>(ids.Count);
        foreach (var chunk in ids.Chunk(500))
        {
            result.AddRange(await db.SaleVoids.AsNoTracking().Where(v => chunk.Contains(v.Id)).ToListAsync(cancellationToken));
        }

        return result;
    }

    public async Task<IReadOnlyList<SaleReturn>> ListReturnsByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var result = new List<SaleReturn>(ids.Count);
        foreach (var chunk in ids.Chunk(500))
        {
            result.AddRange(await db.SaleReturns.AsNoTracking().Where(r => chunk.Contains(r.Id)).ToListAsync(cancellationToken));
        }

        return result;
    }

    public async Task<IReadOnlyList<Sale>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var result = new List<Sale>(ids.Count);
        foreach (var chunk in ids.Chunk(500))
        {
            result.AddRange(await db.Sales.AsNoTracking().Where(s => chunk.Contains(s.Id)).ToListAsync(cancellationToken));
        }

        return result;
    }

    public async Task<IReadOnlyList<Sale>> ListAsync(SaleListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var q = db.Sales.AsNoTracking().Where(s => s.BranchId == query.BranchId && s.OccurredAt >= query.FromUtc && s.OccurredAt < query.ToUtc);
        if (query.UserId is { } userId)
        {
            q = q.Where(s => s.UserId == userId);
        }

        return await q.OrderByDescending(s => s.OccurredAt).Take(query.Take).AsSplitQuery().ToListAsync(cancellationToken);
    }

    public Task<SaleVoid?> GetVoidAsync(Guid saleId, CancellationToken cancellationToken = default) =>
        db.SaleVoids.AsNoTracking().FirstOrDefaultAsync(v => v.SaleId == saleId, cancellationToken);

    public void Add(Sale sale) => db.Sales.Add(sale);

    public void Add(SaleVoid saleVoid) => db.SaleVoids.Add(saleVoid);

    public void Add(SaleReturn saleReturn) => db.SaleReturns.Add(saleReturn);

    public Task<SaleReturn?> GetReturnAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.SaleReturns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, cancellationToken);

    public async Task<IReadOnlyList<SaleReturn>> ListReturnsAsync(Guid saleId, CancellationToken cancellationToken = default) =>
        await db.SaleReturns.AsNoTracking().Where(r => r.SaleId == saleId).OrderBy(r => r.OccurredAt).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<SaleReturn>> ListReturnsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default) =>
        await db.SaleReturns.AsNoTracking().Where(r => r.BranchId == branchId && r.OccurredAt >= fromUtc && r.OccurredAt < toUtc)
            .OrderByDescending(r => r.OccurredAt).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Sale>> ListSpecialAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, string? typeCode,
        CancellationToken cancellationToken = default)
    {
        var q = db.Sales.AsNoTracking().Where(s => s.BranchId == branchId && s.SpecialDiscountType != null && s.Status == SaleStatus.Completed
                                                   && s.OccurredAt >= fromUtc && s.OccurredAt < toUtc);
        if (typeCode is not null)
        {
            q = q.Where(s => s.SpecialDiscountType == typeCode);
        }

        return await q.OrderBy(s => s.OccurredAt).AsSplitQuery().ToListAsync(cancellationToken);
    }

    public async Task<decimal> BnpcPurchasesAsync(IReadOnlyCollection<Guid> beneficiaryIds, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(beneficiaryIds);
        if (beneficiaryIds.Count == 0)
        {
            return 0m;
        }

        var ids = beneficiaryIds.ToList();
        var list = await db.Sales.AsNoTracking()
            .Where(s => s.BeneficiaryId != null && ids.Contains(s.BeneficiaryId.Value) && s.Status == SaleStatus.Completed
                        && s.OccurredAt >= fromUtc && s.OccurredAt < toUtc)
            .AsSplitQuery().ToListAsync(cancellationToken);
        return list.SelectMany(s => s.Lines).Where(l => l.SpecialKind == Domain.Compliance.SpecialDiscountKind.Bnpc).Sum(l => l.Gross.Amount);
    }
}

internal sealed class HeldCartRepository(LocalDbContext db) : IHeldCartRepository
{
    public async Task<IReadOnlyList<HeldCart>> ListAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        await db.HeldCarts.AsNoTracking().Where(h => h.DeviceId == deviceId).OrderBy(h => h.CreatedAt).ToListAsync(cancellationToken);

    public Task<HeldCart?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.HeldCarts.FirstOrDefaultAsync(h => h.Id == id, cancellationToken);

    public void Add(HeldCart cart) => db.HeldCarts.Add(cart);

    public void Remove(HeldCart cart) => db.HeldCarts.Remove(cart);
}

internal sealed class PriceBreakRepository(LocalDbContext db) : IPriceBreakRepository
{
    public async Task<IReadOnlyList<PriceBreak>> ListForProductsAsync(IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        var result = new List<PriceBreak>();
        foreach (var chunk in productIds.Distinct().Chunk(500))
        {
            result.AddRange(await db.PriceBreaks.AsNoTracking().Where(p => chunk.Contains(p.ProductId)).ToListAsync(cancellationToken));
        }

        return result;
    }

    public Task<PriceBreak?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.PriceBreaks.FirstOrDefaultAsync(p => p.Id == id, cancellationToken);

    public void Add(PriceBreak priceBreak) => db.PriceBreaks.Add(priceBreak);
}

/// <summary>Sales settings as versioned rows of <c>business_settings</c> (key "sales").</summary>
internal sealed class SalesSettingsRepository(LocalDbContext db, IIdGenerator ids, IClock clock) : ISalesSettingsRepository
{
    internal const string Key = "sales";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<SalesSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var staged = db.BusinessSettings.Local.Where(s => s.TenantId == tenantId && s.Key == Key).MaxBy(s => s.Version);
        var rows = await db.BusinessSettings.AsNoTracking().Where(s => s.TenantId == tenantId && s.Key == Key).ToListAsync(cancellationToken);
        var current = staged ?? rows.Where(r => r.EffectiveFrom <= now).MaxBy(r => r.Version);
        return current is null
            ? SalesSettings.Default
            : JsonSerializer.Deserialize<SalesSettings>(current.Value, Json) ?? throw new InvalidOperationException("Corrupt sales settings.");
    }

    public async Task SaveAsync(Guid tenantId, SalesSettings settings, Guid? changedBy, CancellationToken cancellationToken = default)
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

using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Sync;

namespace UniversalPOS.Infrastructure.Postgres.Portal;

/// <summary>Expiration dates on the portal (docs/SPRINT-51.md).</summary>
internal sealed class PortalExpiryStore(CloudDbContext db) : IPortalExpiryStore
{
    /// <summary>A sale of an offline counter can still arrive, so a sold-out date is looked at a little longer.</summary>
    private const int ForgetAfterDays = 14;

    public async Task<IReadOnlyList<PortalExpiry>> SoonAsync(Guid tenantId, Guid storeId, DateOnly until, DateTimeOffset now, TimeZoneInfo zone, CancellationToken cancellationToken = default)
    {
        var products = await db.StockExpiries.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.BranchId == storeId && x.ClosedAt == null && !x.UsedUp && x.ExpiresOn <= until)
            .Select(x => x.ProductId).Distinct().ToListAsync(cancellationToken);
        var work = await CloudExpiries.WorkAsync(db, tenantId, storeId, products, now, zone, cancellationToken);
        var old = ExpiryEstimate.Today(now, zone).AddDays(-ForgetAfterDays);
        var sold = work.Values.SelectMany(w => w.Lots).Where(l => l.Left == 0 && l.Lot.ExpiresOn < old).Select(l => l.Lot.Id).ToList();
        if (sold.Count > 0)
        {
            await db.StockExpiries.Where(x => x.TenantId == tenantId && sold.Contains(x.Id)).ExecuteUpdateAsync(u => u.SetProperty(x => x.UsedUp, true), cancellationToken);
        }

        return await NamedAsync(tenantId, work.Values.SelectMany(w => w.Lots).Where(l => l.Left > 0 && l.Lot.ExpiresOn <= until), cancellationToken);
    }

    public async Task<PortalItemExpiries> OfItemAsync(Guid tenantId, Guid storeId, Guid productId, BusinessArea service, DateTimeOffset now, TimeZoneInfo zone,
        CancellationToken cancellationToken = default)
    {
        var (lots, undated) = await CloudExpiries.OfAsync(db, tenantId, storeId, productId, service, now, zone, cancellationToken);
        return new PortalItemExpiries(await NamedAsync(tenantId, lots.Where(l => l.Left > 0), cancellationToken), undated);
    }

    public async Task<PortalExpiry?> OpenAsync(Guid tenantId, Guid storeId, Guid id, CancellationToken cancellationToken = default) =>
        await db.StockExpiries.AsNoTracking().FirstOrDefaultAsync(x => x.TenantId == tenantId && x.BranchId == storeId && x.Id == id && x.ClosedAt == null, cancellationToken) is { } lot
            ? (await NamedAsync(tenantId, [new(lot, lot.Quantity)], cancellationToken)).FirstOrDefault()
            : null;

    public async Task<decimal> AddAsync(Guid tenantId, Guid storeId, Guid productId, BusinessArea service, DateOnly expiresOn, decimal quantity, DateTimeOffset now, TimeZoneInfo zone,
        CancellationToken cancellationToken = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await PortalSupplierStore.LockAsync(db, tenantId, cancellationToken);
        var (_, undated) = await CloudExpiries.OfAsync(db, tenantId, storeId, productId, service, now, zone, cancellationToken);
        if (quantity <= undated)
        {
            await CloudExpiries.FileAsync(db, tenantId, storeId, new CloudExpiryRow(Guid.CreateVersion7(), productId, service, expiresOn, quantity, null, null, now, null), cancellationToken);
            await PortalChanges.NotifyAsync(db, tenantId, storeId, cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }

        return undated;
    }

    public async Task CloseAsync(Guid tenantId, Guid storeId, Guid id, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await CloudExpiries.CloseAsync(db, tenantId, storeId, x => x.Id == id, now, cancellationToken);
        await PortalChanges.NotifyAsync(db, tenantId, storeId, cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public Task<int> DaysAsync(Guid tenantId, Guid storeId, CancellationToken cancellationToken = default) => CloudExpiries.DaysAsync(db, tenantId, storeId, cancellationToken);

    public async Task SetDaysAsync(Guid tenantId, Guid storeId, int days, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await CloudExpiries.SetDaysAsync(db, tenantId, storeId, days, now, cancellationToken);
        await PortalChanges.NotifyAsync(db, tenantId, storeId, cancellationToken);
    }

    /// <summary>With their names, oldest date first. An item the owner deleted is in no list.</summary>
    private async Task<IReadOnlyList<PortalExpiry>> NamedAsync(Guid tenantId, IEnumerable<CloudExpiryLeft> lots, CancellationToken ct)
    {
        var rows = lots.ToList();
        var ids = rows.Select(l => l.Lot.ProductId).Distinct().ToList();
        var names = await (from p in db.Products.AsNoTracking().Where(p => p.TenantId == tenantId && ids.Contains(p.Id))
                           join u in db.Units.AsNoTracking() on p.BaseUnitId equals u.Id into us
                           from u in us.DefaultIfEmpty()
                           select new { p.Id, p.Sku, p.Name, Unit = u == null ? null : u.Code }).ToDictionaryAsync(p => p.Id, ct);
        return rows.Where(l => names.ContainsKey(l.Lot.ProductId)).Select(l => (l, P: names[l.Lot.ProductId]))
            .Select(x => new PortalExpiry(x.l.Lot.Id, x.P.Id, x.P.Sku, x.P.Name, x.P.Unit, x.l.Lot.Area, x.l.Lot.ExpiresOn, x.l.Left))
            .OrderBy(x => x.ExpiresOn).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}

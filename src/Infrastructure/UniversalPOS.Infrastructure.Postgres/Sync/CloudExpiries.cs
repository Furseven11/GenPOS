using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Infrastructure.Postgres.Sync;

/// <param name="Left">Base units that may still be on the shelf.</param>
internal sealed record CloudExpiryLeft(CloudStockExpiryRecord Lot, decimal Left);

/// <summary>Expiration dates on the server (docs/SPRINT-51.md), written the same way for the counters and the portal. ExpiryBook does this on a counter.</summary>
internal static class CloudExpiries
{
    public static Task FileAsync(CloudDbContext db, Guid tenantId, Guid branchId, CloudExpiryRow x, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT reporting.file_stock_expiry({x.Id}, {tenantId}, {branchId}, {x.ProductId}, {(int?)x.Area}::int, {x.ExpiresOn}, {x.Quantity}, {x.MovementId}::uuid,
                {x.DocumentId}::uuid, {x.CreatedAt}, {x.ClosedAt}::timestamptz)
            """, ct);

    public static async Task CloseAsync(CloudDbContext db, Guid tenantId, Guid branchId, Expression<Func<CloudStockExpiryRecord, bool>> which, DateTimeOffset at, CancellationToken ct)
    {
        foreach (var x in await db.StockExpiries.AsNoTracking().Where(x => x.TenantId == tenantId && x.BranchId == branchId && x.ClosedAt == null).Where(which).ToListAsync(ct))
        {
            await FileAsync(db, tenantId, branchId, new CloudExpiryRow(x.Id, x.ProductId, x.Area, x.ExpiresOn, x.Quantity, x.MovementId, x.DocumentId, x.CreatedAt, at), ct);
        }
    }

    public static Task SetDaysAsync(CloudDbContext db, Guid tenantId, Guid branchId, int days, DateTimeOffset at, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT sync.set_expiry_days({tenantId}, {branchId}, {days}, {at})", ct);

    public static async Task<int> DaysAsync(CloudDbContext db, Guid tenantId, Guid branchId, CancellationToken ct) =>
        await db.StockRules.AsNoTracking().Where(r => r.TenantId == tenantId && r.BranchId == branchId).Select(r => (int?)r.ExpiryDays).FirstOrDefaultAsync(ct)
        ?? ExpiryHandler.DefaultWarnDays;

    /// <summary>Goods corrected out of stock as expired, before the stock changes: the oldest expired dates go first, as on a counter.</summary>
    public static async Task TakeExpiredAsync(CloudDbContext db, Guid tenantId, Guid branchId, Guid productId, BusinessArea area, decimal quantity, DateTimeOffset now, TimeZoneInfo zone,
        CancellationToken ct)
    {
        var today = ExpiryEstimate.Today(now, zone);
        var (lots, _) = await OfAsync(db, tenantId, branchId, productId, area, now, zone, ct);
        foreach (var (lot, left) in lots.Where(l => l.Left > 0 && ExpiryEstimate.IsExpired(l.Lot.ExpiresOn, today)))
        {
            if (quantity <= 0)
            {
                return;
            }

            await CloseAsync(db, tenantId, branchId, x => x.Id == lot.Id, now, ct);
            if (left > quantity)
            {
                await FileAsync(db, tenantId, branchId, new CloudExpiryRow(Guid.CreateVersion7(), productId, area, lot.ExpiresOn, left - quantity, null, null, now, null), ct);
            }

            quantity -= left;
        }
    }

    public static async Task<(IReadOnlyList<CloudExpiryLeft> Lots, decimal Undated)> OfAsync(CloudDbContext db, Guid tenantId, Guid branchId, Guid productId, BusinessArea area,
        DateTimeOffset now, TimeZoneInfo zone, CancellationToken ct)
    {
        if ((await WorkAsync(db, tenantId, branchId, [productId], now, zone, ct)).TryGetValue((productId, area), out var found))
        {
            return found;
        }

        var onHand = await db.StockBalances.AsNoTracking().Where(b => b.TenantId == tenantId && b.BranchId == branchId && b.ProductId == productId && b.Area == area)
            .Select(b => b.OnHand).FirstOrDefaultAsync(ct);
        return ([], Math.Max(0, onHand));
    }

    /// <summary>What is left of every open date of these items, oldest first, and how much has no date. Only items and services that have one.</summary>
    public static async Task<IReadOnlyDictionary<(Guid ProductId, BusinessArea Area), (IReadOnlyList<CloudExpiryLeft> Lots, decimal Undated)>> WorkAsync(CloudDbContext db, Guid tenantId,
        Guid branchId, IReadOnlyCollection<Guid> productIds, DateTimeOffset now, TimeZoneInfo zone, CancellationToken ct)
    {
        var result = new Dictionary<(Guid, BusinessArea), (IReadOnlyList<CloudExpiryLeft>, decimal)>();
        var all = db.StockExpiries.AsNoTracking().Where(x => x.TenantId == tenantId && x.BranchId == branchId);
        var open = productIds.Count == 0 ? [] : await all.Where(x => productIds.Contains(x.ProductId) && x.ClosedAt == null && !x.UsedUp).ToListAsync(ct);
        if (open.Count == 0)
        {
            return result;
        }

        var today = ExpiryEstimate.Today(now, zone);
        var expired = open.Where(l => ExpiryEstimate.IsExpired(l.ExpiresOn, today)).ToList();
        var past = new List<CloudStockExpiryRecord>();
        if (expired.Count > 0)
        {
            var (items, closedAfter, from) = (expired.Select(l => l.ProductId).Distinct().ToList(), expired.Min(l => ExpiryEstimate.StoppedAt(Lot(l), zone)), expired.Min(l => l.ExpiresOn));
            past = await all.Where(x => items.Contains(x.ProductId) && ((x.ClosedAt != null && x.ClosedAt > closedAfter) || (x.ClosedAt == null && x.UsedUp && x.ExpiresOn >= from)))
                .ToListAsync(ct);
        }

        var ids = open.Select(l => l.ProductId).Distinct().ToList();
        var onHand = await db.StockBalances.AsNoTracking().Where(b => b.TenantId == tenantId && b.BranchId == branchId && ids.Contains(b.ProductId))
            .ToDictionaryAsync(b => (b.ProductId, b.Area), b => b.OnHand, ct);
        var others = past.ToLookup(l => (l.ProductId, l.Area));
        var groups = open.GroupBy(l => (l.ProductId, l.Area)).Select(g => (g.Key, Open: g.OrderBy(l => l.ExpiresOn).ThenBy(l => l.CreatedAt).ToList(),
            Lots: g.Concat(others[g.Key]).Select(Lot).ToList())).ToList();
        var asked = groups.SelectMany(g => ExpiryEstimate.Moments(g.Lots, today, zone).Select(at => (g.Key.ProductId, g.Key.Area, At: at))).ToList();
        var changed = new Dictionary<(Guid, BusinessArea, DateTimeOffset), decimal>();
        if (asked.Count > 0)
        {
            var (products, areas, moments) = (asked.Select(a => a.ProductId).ToArray(), asked.Select(a => (int)a.Area).ToArray(), asked.Select(a => a.At).ToArray());
            var sums = await db.Database.SqlQuery<MomentSum>($"""
                SELECT q.n::int AS n, (SELECT COALESCE(SUM(m.quantity_delta), 0) FROM reporting.stock_movements m WHERE m.tenant_id = {tenantId} AND m.branch_id = {branchId}
                    AND m.product_id = q.product AND m.area = q.area AND m.occurred_at > q.at) AS total
                FROM unnest({products}, {areas}, {moments}) WITH ORDINALITY AS q(product, area, at, n)
                """).ToListAsync(ct);
            foreach (var s in sums)
            {
                changed[asked[s.N - 1]] = s.Total;
            }
        }

        foreach (var (key, lots, known) in groups)
        {
            var left = ExpiryEstimate.Work(known, onHand.GetValueOrDefault(key), at => changed[(key.ProductId, key.Area, at)], today, zone);
            result[key] = (lots.ConvertAll(l => new CloudExpiryLeft(l, left.Left[l.Id])), left.Undated);
        }

        return result;
    }

    private static ExpiryLot Lot(CloudStockExpiryRecord l) => new(l.Id, l.ExpiresOn, l.Quantity, l.CreatedAt, l.ClosedAt, l.UsedUp);

    private sealed record MomentSum(int N, decimal Total);
}

using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Reports;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Sync;

namespace UniversalPOS.Infrastructure.Postgres.Portal;

internal sealed class PortalInventoryQueries(CloudDbContext db) : IPortalInventoryQueries
{
    public async Task<InventoryFacts> FactsAsync(Guid tenantId, Guid? storeId, PortalItemQuery query, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var products = await (from p in PortalCatalogStore.Matching(db.Products.AsNoTracking().Where(p => p.TenantId == tenantId && p.Type == "Stock"), query)
                              join c in db.Categories.AsNoTracking() on p.CategoryId equals c.Id into cs
                              from c in cs.DefaultIfEmpty()
                              join u in db.Units.AsNoTracking() on p.BaseUnitId equals u.Id into us
                              from u in us.DefaultIfEmpty()
                              select new { p.Id, p.Sku, p.Name, p.IsActive, Category = c == null ? null : c.Name, Unit = u == null ? null : new UnitWords(u.Id, u.Code, u.Name, true) })
            .ToListAsync(cancellationToken);
        var notSold = query.NotSoldHere.ToHashSet();
        var items = products.ConvertAll(p => new InventoryItem(p.Id, p.Sku, p.Name, p.Category, p.Unit?.Label, p.IsActive && !notSold.Contains(p.Id)));

        var balances = (await db.StockBalances.AsNoTracking().Where(b => b.TenantId == tenantId && (storeId == null || b.BranchId == storeId))
            .Select(b => new { b.BranchId, b.ProductId, b.Area, b.OnHand, b.AverageCost }).ToListAsync(cancellationToken))
            .ConvertAll(b => new InventoryBalance(new StockPlace(b.BranchId, b.ProductId, b.Area), b.OnHand, b.AverageCost));
        var flows = (await db.StockMovements.AsNoTracking()
            .Where(m => m.TenantId == tenantId && (storeId == null || m.BranchId == storeId) && m.OccurredAt >= fromUtc)
            .GroupBy(m => new { m.BranchId, m.ProductId, m.Area, m.Type, After = m.OccurredAt >= toUtc })
            .Select(g => new { g.Key, Quantity = g.Sum(m => m.QuantityDelta), Times = g.Sum(m => m.ReversalOfId == null ? 1 : -1) })
            .ToListAsync(cancellationToken))
            .ConvertAll(f => new InventoryFlow(new StockPlace(f.Key.BranchId, f.Key.ProductId, f.Key.Area), f.Key.Type, f.Key.After, f.Quantity, f.Times));

        // A count can't be taken back. One that was the same as the stock leaves no stock change; counters say so since docs/SPRINT-52.md. By the day it arrived, which has an index.
        var service = query.Service?.ToString();
        var since = fromUtc.AddDays(-1);
        var counted = await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT p.value::uuid AS "Value"
            FROM sync.sync_inbox i, LATERAL jsonb_array_elements_text(CASE WHEN jsonb_typeof(i.payload->'counted') = 'array' THEN i.payload->'counted' ELSE '[]'::jsonb END) p
            WHERE i.tenant_id = {tenantId} AND i.processing_status = {CloudInboxProcessing.Processed} AND i.received_at >= {since}
                AND i.event_type = {InventoryEvents.DocumentPosted} AND i.occurred_at >= {fromUtc} AND i.occurred_at < {toUtc}
                AND ({storeId}::uuid IS NULL OR i.branch_id = {storeId}::uuid)
                AND ({service}::text IS NULL OR i.payload->>'area' IS NULL OR i.payload->>'area' = {service}::text)
            """).ToListAsync(cancellationToken);
        return new InventoryFacts(items, balances, flows, counted.ToHashSet());
    }

    public async Task<IReadOnlyList<InventoryCostStep>> CostsAsync(Guid tenantId, Guid? storeId, IReadOnlyCollection<Guid> products, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default) =>
        (await db.StockMovements.AsNoTracking()
            .Where(m => m.TenantId == tenantId && (storeId == null || m.BranchId == storeId) && m.OccurredAt < toUtc && products.Contains(m.ProductId))
            .OrderBy(m => m.Seq)
            .Select(m => new { m.BranchId, m.ProductId, m.Area, m.Type, m.QuantityDelta, m.UnitCost, TakesBack = m.ReversalOfId != null })
            .ToListAsync(cancellationToken))
        .ConvertAll(m => new InventoryCostStep(new StockPlace(m.BranchId, m.ProductId, m.Area), m.Type, m.QuantityDelta, m.UnitCost, m.TakesBack));
}

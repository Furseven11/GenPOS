using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;
using UniversalPOS.Infrastructure.Postgres.Sync;

namespace UniversalPOS.Infrastructure.Postgres.Portal;

/// <summary>Stock changed on the portal (docs/SPRINT-23.md). Every movement goes through reporting.file_stock_movement, like the tills' ones.</summary>
internal sealed class PortalStockStore(CloudDbContext db) : IPortalStockStore
{
    public async Task<(IReadOnlyList<PortalStockItem> Rows, int Total)> ItemsAsync(Guid tenantId, Guid storeId, PortalItemQuery query, bool lowOnly, int skip, int take,
        CancellationToken cancellationToken = default)
    {
        var q = Items(tenantId, storeId, query);
        if (lowOnly)
        {
            q = q.Where(x => x.Level > 0 && x.OnHand <= x.Level);
        }

        var total = await q.CountAsync(cancellationToken);
        var rows = await q.OrderBy(x => x.Name).ThenBy(x => x.Sku).Skip(skip).Take(take).ToListAsync(cancellationToken);
        return ((await WithOthersAsync(tenantId, storeId, rows.Select(Item).ToList(), id => query.Service is null ? null
            : query.Elsewhere?.Where(e => e.Value.Contains(id)).Select(e => (BusinessArea?)e.Key).FirstOrDefault() ?? query.Service, cancellationToken)), total);
    }

    public async Task<PortalStockItem?> ItemAsync(Guid tenantId, Guid storeId, Guid productId, BusinessArea? service, CancellationToken cancellationToken = default) =>
        await Items(tenantId, storeId, Everything with { Service = service }).FirstOrDefaultAsync(x => x.Id == productId, cancellationToken) is { } row
            ? (await WithOthersAsync(tenantId, storeId, [Item(row)], _ => service, cancellationToken))[0]
            : null;

    /// <summary>Adds what the other services have, so nobody looks for goods that are only in another place.</summary>
    private async Task<IReadOnlyList<PortalStockItem>> WithOthersAsync(Guid tenantId, Guid storeId, List<PortalStockItem> items, Func<Guid, BusinessArea?> place, CancellationToken ct)
    {
        var ids = items.ConvertAll(i => i.ProductId);
        var all = (await db.StockBalances.AsNoTracking().Where(b => b.TenantId == tenantId && b.BranchId == storeId && b.OnHand != 0 && ids.Contains(b.ProductId))
            .OrderBy(b => b.Area).ToListAsync(ct)).ToLookup(b => b.ProductId);
        return items.ConvertAll(i => place(i.ProductId) is { } here
            ? i with { Others = all[i.ProductId].Where(b => b.Area != here).Select(b => new PortalServiceStock(b.Area, b.OnHand)).ToList() }
            : i);
    }

    public async Task<IReadOnlyList<PortalServiceStock>> ServicesAsync(Guid tenantId, Guid? storeId, Guid productId, CancellationToken cancellationToken = default) =>
        (await db.StockBalances.AsNoTracking().Where(b => b.TenantId == tenantId && (storeId == null || b.BranchId == storeId) && b.ProductId == productId)
            .ToListAsync(cancellationToken)).GroupBy(b => b.Area).OrderBy(g => g.Key)
            .Select(g => new PortalServiceStock(g.Key, g.Any(b => b.OnHand < 0) ? g.Min(b => b.OnHand) : g.Sum(b => b.OnHand))).ToList();

    private sealed class Row
    {
        public Guid Id { get; init; }
        public string Sku { get; init; } = null!;
        public string Name { get; init; } = null!;
        public string? Unit { get; init; }
        public bool IsActive { get; init; }
        public decimal OnHand { get; init; }
        public decimal Cost { get; init; }
        public decimal Level { get; init; }
    }

    private static PortalStockItem Item(Row x) => new(x.Id, x.Sku, x.Name, x.Unit, x.IsActive, x.OnHand, x.Cost, x.Level);

    private static readonly PortalItemQuery Everything = new(null, null, false, null);

    /// <summary>Stock items of the business with their stock in one store. Hidden ones only while something is left.</summary>
    private IQueryable<Row> Items(Guid tenantId, Guid storeId, PortalItemQuery query)
    {
        var balances = db.StockBalances.AsNoTracking().Where(b => b.TenantId == tenantId && b.BranchId == storeId);
        var set = db.StockLevels.AsNoTracking().Where(l => l.TenantId == tenantId && l.BranchId == storeId);
        if (query.Service is { } service)
        {
            Guid[] At(BusinessArea a) => query.Elsewhere?.GetValueOrDefault(a) ?? [];
            var (store, food, fast, gadgets) = (At(BusinessArea.Store), At(BusinessArea.Carinderia), At(BusinessArea.FastFood), At(BusinessArea.Gadgets));
            Guid[] moved = [.. store, .. food, .. fast, .. gadgets];
            balances = balances.Where(b => (b.Area == service && !moved.Contains(b.ProductId)) || (b.Area == BusinessArea.Store && store.Contains(b.ProductId))
                || (b.Area == BusinessArea.Carinderia && food.Contains(b.ProductId)) || (b.Area == BusinessArea.FastFood && fast.Contains(b.ProductId))
                || (b.Area == BusinessArea.Gadgets && gadgets.Contains(b.ProductId)));
            set = set.Where(l => (l.Area == service && !moved.Contains(l.ProductId)) || (l.Area == BusinessArea.Store && store.Contains(l.ProductId))
                || (l.Area == BusinessArea.Carinderia && food.Contains(l.ProductId)) || (l.Area == BusinessArea.FastFood && fast.Contains(l.ProductId))
                || (l.Area == BusinessArea.Gadgets && gadgets.Contains(l.ProductId)));
        }

        // One row per product: with one service it is that service's own, otherwise all services added up.
        var stock = balances.GroupBy(b => b.ProductId).Select(g => new
        {
            ProductId = g.Key, Services = g.Count(), OnHand = g.Sum(b => b.OnHand), Value = g.Sum(b => b.OnHand * b.AverageCost), HighestCost = g.Max(b => b.AverageCost),
        });
        var notSold = query.NotSoldHere.ToArray();
        var levels = set.GroupBy(l => l.ProductId).Select(g => new { ProductId = g.Key, ReorderLevel = g.Sum(l => l.ReorderLevel) });
        return
        from p in PortalCatalogStore.Matching(db.Products.AsNoTracking().Where(p => p.TenantId == tenantId && p.Type == "Stock"), query)
        join b in stock on p.Id equals b.ProductId into bs
        from b in bs.DefaultIfEmpty()
        join l in levels on p.Id equals l.ProductId into ls
        from l in ls.DefaultIfEmpty()
        join u in db.Units.AsNoTracking() on p.BaseUnitId equals u.Id into us
        from u in us.DefaultIfEmpty()
        where (p.IsActive && !notSold.Contains(p.Id)) || ((decimal?)b.OnHand ?? 0) != 0 // a missing group is NULL; comparing the group itself has no SQL
        select new Row
        {
            Id = p.Id, Sku = p.Sku, Name = p.Name, Unit = u == null ? null : u.Code, IsActive = p.IsActive, OnHand = (decimal?)b.OnHand ?? 0,
            Cost = b.Services > 1 && b.OnHand > 0 ? Math.Round(b.Value / b.OnHand, 4) : (decimal?)b.HighestCost ?? 0, Level = (decimal?)l.ReorderLevel ?? 0,
        };
    }

    public async Task<IReadOnlyList<PortalStockEntry>> HistoryAsync(Guid tenantId, Guid storeId, Guid productId, BusinessArea? service, int max, CancellationToken cancellationToken = default)
    {
        var rows = await (from m in db.StockMovements.AsNoTracking()
                              .Where(m => m.TenantId == tenantId && m.BranchId == storeId && m.ProductId == productId && (service == null || m.Area == service))
                              .OrderByDescending(m => m.Seq).Take(max)
                          join d in db.Devices.AsNoTracking() on m.DeviceId equals d.Id into ds
                          from d in ds.DefaultIfEmpty()
                          join w in db.PortalStockDocuments.AsNoTracking() on m.DocumentId equals w.Id into ws
                          from w in ws.DefaultIfEmpty()
                          orderby m.Seq descending
                          select new { m.Id, m.OccurredAt, m.Type, m.QuantityDelta, m.UnitCost, m.Reason, m.DeviceId, Device = d == null ? null : d.DeviceName,
                              Number = w == null ? null : w.Number, Document = w == null ? (Guid?)null : w.Id, m.DocumentId, m.Area,
                              IsTransfer = db.TransferEvents.Any(t => t.TenantId == tenantId && t.TransferId == m.DocumentId) })
            .ToListAsync(cancellationToken);
        return rows.Select(r => new PortalStockEntry(r.Id, r.OccurredAt, r.Type, r.QuantityDelta, r.UnitCost, r.Reason,
            r.Device ?? (r.Number is null && r.DeviceId is not null ? "A counter" : null), r.Number, r.Document)
        {
            // The same kinds of change also move goods between two services of the branch; only those between branches have a page.
            TransferId = r.IsTransfer ? r.DocumentId : null, Service = r.Area,
        }).ToList();
    }

    public async Task<IReadOnlyList<PortalStockDocument>> DocumentsAsync(Guid tenantId, Guid? storeId, BusinessArea? service, int max, CancellationToken cancellationToken = default) =>
        (await Documents(tenantId).Where(x => storeId == null || x.Doc.BranchId == storeId)
            .Where(x => service == null || x.Doc.Area == null || x.Doc.Area == service || x.Doc.ToArea == service).OrderByDescending(x => x.Doc.PostedAt).ThenByDescending(x => x.Doc.Id)
            .Take(max).ToListAsync(cancellationToken)).Select(x => Map(x.Doc, x.ReversedBy)).ToList();

    private sealed class DocumentRow
    {
        public CloudPortalStockDocumentRecord Doc { get; init; } = null!;
        public string? ReversedBy { get; init; }
    }

    private IQueryable<DocumentRow> Documents(Guid tenantId) =>
        from d in db.PortalStockDocuments.AsNoTracking().Where(d => d.TenantId == tenantId)
        join r in db.PortalStockDocuments.AsNoTracking() on (Guid?)d.Id equals r.ReversalOfId into rs
        from r in rs.DefaultIfEmpty()
        select new DocumentRow { Doc = d, ReversedBy = r == null ? null : r.Number };

    private static PortalStockDocument Map(CloudPortalStockDocumentRecord d, string? reversedBy) =>
        new(d.Id, d.BranchId, d.Number, d.Type, d.Supplier, d.Reference, d.Reason, d.Notes, d.PostedAt, d.ReversalOfId, reversedBy) { Service = d.Area, ToService = d.ToArea };

    public async Task<(PortalStockDocument Document, IReadOnlyList<PortalStockDocumentLine> Lines)?> DocumentAsync(Guid tenantId, Guid id,
        CancellationToken cancellationToken = default)
    {
        if (await Documents(tenantId).FirstOrDefaultAsync(x => x.Doc.Id == id, cancellationToken) is not { } found)
        {
            return null;
        }

        var lines = await (from m in db.StockMovements.AsNoTracking()
                               .Where(m => m.TenantId == tenantId && m.BranchId == found.Doc.BranchId && m.DocumentId == id && m.DeviceId == null)
                           join p in db.Products.IgnoreQueryFilters().AsNoTracking() on m.ProductId equals p.Id into ps
                           from p in ps.DefaultIfEmpty()
                           join u in db.Units.AsNoTracking() on m.UnitId equals u.Id into us
                           from u in us.DefaultIfEmpty()
                           orderby m.Seq
                           select new PortalStockDocumentLine(m.Id, m.ProductId, p == null ? "" : p.Sku, p == null ? "?" : p.Name,
                               u == null ? null : new UnitWords(u.Id, u.Code, u.Name, true).Label,
                               m.QuantityEntered, m.QuantityDelta, m.UnitCost, m.UnitId, m.Type) { Service = m.Area })
            .ToListAsync(cancellationToken);
        if (found.Doc.LineRemarks is { } json && JsonSerializer.Deserialize<Dictionary<Guid, string>>(json) is { } remarks)
        {
            lines = lines.Select(l => l with { Remark = remarks.GetValueOrDefault(l.MovementId) }).ToList();
        }

        var dates = await db.StockExpiries.AsNoTracking().Where(x => x.TenantId == tenantId && x.BranchId == found.Doc.BranchId && x.DocumentId == id && x.MovementId != null)
            .ToDictionaryAsync(x => x.MovementId!.Value, x => x.ExpiresOn, cancellationToken);
        if (dates.Count > 0)
        {
            lines = lines.Select(l => dates.TryGetValue(l.MovementId, out var day) ? l with { ExpiresOn = day } : l).ToList();
        }

        return (Map(found.Doc, found.ReversedBy), lines);
    }

    public async Task<PortalStockPosted> PostAsync(PortalStockPost post, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);
        var (tenant, store) = (post.TenantId, post.StoreId);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(tenant, cancellationToken);
        if (await db.PortalStockDocuments.AsNoTracking().Where(d => d.TenantId == tenant && d.Id == post.Id).Select(d => d.Number)
                .FirstOrDefaultAsync(cancellationToken) is { } earlier)
        {
            return new PortalStockPosted(earlier, null, AlreadyPosted: true);
        }

        if (post.ReversalOfId is { } original && await db.PortalStockDocuments.AnyAsync(d => d.TenantId == tenant && d.ReversalOfId == original, cancellationToken))
        {
            return new PortalStockPosted(null, "This was already cancelled.");
        }

        var ids = post.Lines.Select(l => l.ProductId).Distinct().ToList();
        if (post.OnlyWithoutHistory && await db.StockMovements.AnyAsync(m => m.TenantId == tenant && m.BranchId == store && ids.Contains(m.ProductId)
                && m.Area == post.Service, cancellationToken))
        {
            return new PortalStockPosted(null, "This item already has stock changes in that branch. Use \"Correct stock\" instead.");
        }

        var balances = await db.StockBalances.AsNoTracking().Where(b => b.TenantId == tenant && b.BranchId == store && ids.Contains(b.ProductId))
            .ToDictionaryAsync(b => (b.ProductId, b.Area), cancellationToken);
        foreach (var item in post.Lines.GroupBy(l => (l.ProductId, l.Service)))
        {
            var change = item.Sum(l => l.Delta);
            var onHand = balances.GetValueOrDefault(item.Key)?.OnHand ?? 0;
            if (change < 0 && onHand + change < 0)
            {
                return new PortalStockPosted(null, string.Create(CultureInfo.InvariantCulture,
                    $"{item.First().ProductName}: only {onHand:0.####} in stock now, so {-change:0.####} can't be taken out."));
            }
        }

        if (post.ClosesExpiry is { } closes && !await db.StockExpiries.AnyAsync(x => x.TenantId == tenant && x.BranchId == store && x.Id == closes && x.ClosedAt == null, cancellationToken))
        {
            return new PortalStockPosted(null, "This date was already taken out or removed.");
        }

        if (post.Owed is { Count: > 0 } owes && await PortalSupplierStore.MissingAsync(db, tenant, owes, cancellationToken) is { } missing)
        {
            return new PortalStockPosted(null, missing);
        }

        var remarks = post.Lines.Where(l => l.Remark is not null).ToDictionary(l => l.MovementId, l => l.Remark);
        var next = await db.PortalStockDocuments.CountAsync(d => d.TenantId == tenant && d.BranchId == store, cancellationToken) + 1;
        var number = string.Create(CultureInfo.InvariantCulture, $"WEB-{next:000000}");
        db.PortalStockDocuments.Add(new CloudPortalStockDocumentRecord
        {
            Id = post.Id, TenantId = tenant, BranchId = store, Number = number, Type = post.Type, Supplier = post.Supplier, Reference = post.Reference,
            Reason = post.Reason, Notes = post.Notes, PostedAt = at, PostedBy = post.UserId, ReversalOfId = post.ReversalOfId,
            LineRemarks = remarks.Count == 0 ? null : JsonSerializer.Serialize(remarks), Area = post.Service, ToArea = post.ToService,
        });
        PortalSupplierStore.Add(db, tenant, store, post.UserId, post.Id, number, post.Owed ?? [], at);
        await db.SaveChangesAsync(cancellationToken);
        if (post.ClosesExpiry is not null || post.ReversalOfId is not null)
        {
            await CloudExpiries.CloseAsync(db, tenant, store, x => x.Id == post.ClosesExpiry || (post.ReversalOfId != null && x.DocumentId == post.ReversalOfId), at, cancellationToken);
        }
        else
        {
            // Before the stock changes: what is left of each date is worked out from it.
            foreach (var l in post.Lines.Where(l => l.Delta < 0 && l.Reason == nameof(AdjustmentReason.Expired)))
            {
                await CloudExpiries.TakeExpiredAsync(db, tenant, store, l.ProductId, l.Service, -l.Delta, at, post.Zone, cancellationToken);
            }
        }

        foreach (var l in post.Lines)
        {
            // No device and no till user: the portal's sign-in is not one of the store's users. The document says who it was.
            // Goods that go to another service take the cost of the one they leave.
            var from = post.ToService is null ? l.Service : post.Service ?? l.Service;
            var cost = l.UnitCost ?? (balances.GetValueOrDefault((l.ProductId, from)) is { AverageCost: > 0 } own ? own.AverageCost
                : balances.Values.Where(b => b.ProductId == l.ProductId).OrderBy(b => b.Area).Select(b => b.AverageCost).FirstOrDefault(c => c > 0));
            var unit = l.UnitId == Guid.Empty ? (Guid?)null : l.UnitId;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT reporting.file_stock_movement({l.MovementId}, {tenant}, {store}, {l.ProductId}, {l.Type}, {l.Delta}, {cost}, {at}, {(Guid?)null}::uuid,
                    {(Guid?)null}::uuid, {unit}::uuid, {l.QuantityEntered}, {post.Id}, {l.Reason}, {l.ReversalOfId}::uuid, {(int)l.Service})
                """, cancellationToken);
            if (l.ExpiresOn is { } expires)
            {
                await CloudExpiries.FileAsync(db, tenant, store, new CloudExpiryRow(Guid.CreateVersion7(), l.ProductId, l.Service, expires, l.Delta, l.MovementId, post.Id, at, null),
                    cancellationToken);
            }
        }

        if (post.Type == nameof(StockDocumentType.Delivery))
        {
            if (post.ReversalOfId is { } cancelled)
            {
                await CloudDeliveries.CancelAsync(db, tenant, store, cancelled, at, cancellationToken);
            }
            else
            {
                // Nothing in the supplier's account means that it was paid in full.
                await CloudDeliveries.FileAsync(db, tenant, store, new CloudDeliveryRow(post.Id, null, number, post.Supplier, post.Reference, post.Notes, post.Service, at,
                    post.Lines.Sum(l => decimal.Round(l.Delta * (l.UnitCost ?? 0), 2, MidpointRounding.AwayFromZero)), post.Lines.Count, 0), cancellationToken);
            }

            foreach (var supplier in (post.Owed ?? []).Select(o => o.SupplierId).Distinct())
            {
                await CloudDeliveries.SettleAsync(db, tenant, store, supplier, cancellationToken);
            }
        }

        await PortalChanges.NotifyAsync(db, tenant, store, cancellationToken);
        if (post.Units is { Count: > 0 } units)
        {
            await PortalSerialStore.WriteAsync(db, tenant, new PortalSerialWrite(store, units, post.Id, number), at, cancellationToken);
            await PortalChanges.NotifyAsync(db, tenant, null, cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
        return new PortalStockPosted(number, null);
    }

    public async Task SetLevelAsync(Guid tenantId, Guid storeId, Guid productId, BusinessArea service, decimal level, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(tenantId, cancellationToken);
        var version = await db.StockLevels.AsNoTracking().Where(l => l.TenantId == tenantId && l.BranchId == storeId && l.ProductId == productId && l.Area == service)
            .Select(l => (long?)l.RowVersion).FirstOrDefaultAsync(cancellationToken) ?? 0;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT reporting.file_stock_level({tenantId}, {storeId}, {productId}, {level}, {version + 1}, {at}, {(int)service})", cancellationToken);
        await PortalChanges.NotifyAsync(db, tenantId, storeId, cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    /// <summary>The same lock the filing functions take: nothing is filed for this business until this is saved.</summary>
    private Task LockAsync(Guid tenantId, CancellationToken ct) => PortalSupplierStore.LockAsync(db, tenantId, ct);
}

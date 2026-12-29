using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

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
        return (rows.Select(Item).ToList(), total);
    }

    public async Task<PortalStockItem?> ItemAsync(Guid tenantId, Guid storeId, Guid productId, CancellationToken cancellationToken = default) =>
        await Items(tenantId, storeId).FirstOrDefaultAsync(x => x.Id == productId, cancellationToken) is { } row ? Item(row) : null;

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
    private IQueryable<Row> Items(Guid tenantId, Guid storeId, PortalItemQuery? query = null) =>
        from p in PortalCatalogStore.Matching(db.Products.AsNoTracking().Where(p => p.TenantId == tenantId && p.Type == "Stock"), query ?? Everything)
        join b in db.StockBalances.AsNoTracking().Where(b => b.TenantId == tenantId && b.BranchId == storeId) on p.Id equals b.ProductId into bs
        from b in bs.DefaultIfEmpty()
        join l in db.StockLevels.AsNoTracking().Where(l => l.TenantId == tenantId && l.BranchId == storeId) on p.Id equals l.ProductId into ls
        from l in ls.DefaultIfEmpty()
        join u in db.Units.AsNoTracking() on p.BaseUnitId equals u.Id into us
        from u in us.DefaultIfEmpty()
        where p.IsActive || (b != null && b.OnHand != 0)
        select new Row
        {
            Id = p.Id, Sku = p.Sku, Name = p.Name, Unit = u == null ? null : u.Code, IsActive = p.IsActive, OnHand = b == null ? 0 : b.OnHand,
            Cost = b == null ? 0 : b.AverageCost, Level = l == null ? 0 : l.ReorderLevel,
        };

    public async Task<IReadOnlyList<PortalStockEntry>> HistoryAsync(Guid tenantId, Guid storeId, Guid productId, int max, CancellationToken cancellationToken = default)
    {
        var rows = await (from m in db.StockMovements.AsNoTracking()
                              .Where(m => m.TenantId == tenantId && m.BranchId == storeId && m.ProductId == productId).OrderByDescending(m => m.Seq).Take(max)
                          join d in db.Devices.AsNoTracking() on m.DeviceId equals d.Id into ds
                          from d in ds.DefaultIfEmpty()
                          join w in db.PortalStockDocuments.AsNoTracking() on m.DocumentId equals w.Id into ws
                          from w in ws.DefaultIfEmpty()
                          orderby m.Seq descending
                          select new { m.Id, m.OccurredAt, m.Type, m.QuantityDelta, m.UnitCost, m.Reason, m.DeviceId, Device = d == null ? null : d.DeviceName,
                              Number = w == null ? null : w.Number, Document = w == null ? (Guid?)null : w.Id, m.DocumentId })
            .ToListAsync(cancellationToken);
        return rows.Select(r => new PortalStockEntry(r.Id, r.OccurredAt, r.Type, r.QuantityDelta, r.UnitCost, r.Reason,
            r.Device ?? (r.Number is null && r.DeviceId is not null ? "A counter" : null), r.Number, r.Document)
        {
            TransferId = r.Type is nameof(StockMovementType.TransferOut) or nameof(StockMovementType.TransferIn) or nameof(StockMovementType.TransferBack) ? r.DocumentId : null,
        }).ToList();
    }

    public async Task<IReadOnlyList<PortalStockDocument>> DocumentsAsync(Guid tenantId, Guid? storeId, int max, CancellationToken cancellationToken = default) =>
        (await Documents(tenantId).Where(x => storeId == null || x.Doc.BranchId == storeId).OrderByDescending(x => x.Doc.PostedAt).ThenByDescending(x => x.Doc.Id)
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
        new(d.Id, d.BranchId, d.Number, d.Type, d.Supplier, d.Reference, d.Reason, d.Notes, d.PostedAt, d.ReversalOfId, reversedBy);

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
                           select new PortalStockDocumentLine(m.Id, m.ProductId, p == null ? "" : p.Sku, p == null ? "?" : p.Name, u == null ? null : u.Code,
                               m.QuantityEntered, m.QuantityDelta, m.UnitCost, m.UnitId, m.Type))
            .ToListAsync(cancellationToken);
        if (found.Doc.LineRemarks is { } json && JsonSerializer.Deserialize<Dictionary<Guid, string>>(json) is { } remarks)
        {
            lines = lines.Select(l => l with { Remark = remarks.GetValueOrDefault(l.MovementId) }).ToList();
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
        if (post.OnlyWithoutHistory && await db.StockMovements.AnyAsync(m => m.TenantId == tenant && m.BranchId == store && ids.Contains(m.ProductId), cancellationToken))
        {
            return new PortalStockPosted(null, "This item already has stock changes in that branch. Use \"Correct stock\" instead.");
        }

        var balances = await db.StockBalances.AsNoTracking().Where(b => b.TenantId == tenant && b.BranchId == store && ids.Contains(b.ProductId))
            .ToDictionaryAsync(b => b.ProductId, cancellationToken);
        foreach (var item in post.Lines.GroupBy(l => l.ProductId))
        {
            var change = item.Sum(l => l.Delta);
            var onHand = balances.GetValueOrDefault(item.Key)?.OnHand ?? 0;
            if (change < 0 && onHand + change < 0)
            {
                return new PortalStockPosted(null, string.Create(CultureInfo.InvariantCulture,
                    $"{item.First().ProductName}: only {onHand:0.####} in stock now, so {-change:0.####} can't be taken out."));
            }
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
            LineRemarks = remarks.Count == 0 ? null : JsonSerializer.Serialize(remarks),
        });
        PortalSupplierStore.Add(db, tenant, store, post.UserId, post.Id, number, post.Owed ?? [], at);
        await db.SaveChangesAsync(cancellationToken);
        foreach (var l in post.Lines)
        {
            // No device and no till user: the portal's sign-in is not one of the store's users. The document says who it was.
            var cost = l.UnitCost ?? balances.GetValueOrDefault(l.ProductId)?.AverageCost ?? 0;
            var unit = l.UnitId == Guid.Empty ? (Guid?)null : l.UnitId;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT reporting.file_stock_movement({l.MovementId}, {tenant}, {store}, {l.ProductId}, {l.Type}, {l.Delta}, {cost}, {at}, {(Guid?)null}::uuid,
                    {(Guid?)null}::uuid, {unit}::uuid, {l.QuantityEntered}, {post.Id}, {l.Reason}, {l.ReversalOfId}::uuid)
                """, cancellationToken);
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

    public async Task SetLevelAsync(Guid tenantId, Guid storeId, Guid productId, decimal level, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(tenantId, cancellationToken);
        var version = await db.StockLevels.AsNoTracking().Where(l => l.TenantId == tenantId && l.BranchId == storeId && l.ProductId == productId)
            .Select(l => (long?)l.RowVersion).FirstOrDefaultAsync(cancellationToken) ?? 0;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT reporting.file_stock_level({tenantId}, {storeId}, {productId}, {level}, {version + 1}, {at})", cancellationToken);
        await PortalChanges.NotifyAsync(db, tenantId, storeId, cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    /// <summary>The same lock the filing functions take: nothing is filed for this business until this is saved.</summary>
    private Task LockAsync(Guid tenantId, CancellationToken ct) => PortalSupplierStore.LockAsync(db, tenantId, ct);
}

using UniversalPOS.Infrastructure.Postgres.Persistence.Records;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.EServices;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Sales;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Sales;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Sync;

namespace UniversalPOS.Infrastructure.Postgres.Portal;

/// <summary>Portal side of the master store (Sprint 10 Step 3). Every query and write is limited to the caller's business.</summary>
internal sealed class PortalCatalogStore(CloudDbContext db) : IPortalCatalogStore
{
    /// <summary>A deleted record keeps its place as a short note with this field, so that no counter brings it back (docs/SPRINT-28.md).</summary>
    private const string DeletedMark = "deletedAt";

    public async Task<(IReadOnlyList<PortalProductRow> Rows, int Total)> ProductsAsync(Guid tenantId, PortalItemQuery query, int skip, int take,
        CancellationToken cancellationToken = default)
    {
        var q = Matching(db.Products.AsNoTracking().Where(p => p.TenantId == tenantId), query);

        var total = await q.CountAsync(cancellationToken);
        var rows = await (from p in q
                          join c in db.Categories.AsNoTracking() on p.CategoryId equals c.Id into cs
                          from c in cs.DefaultIfEmpty()
                          join u in db.Units.AsNoTracking() on p.BaseUnitId equals u.Id into us
                          from u in us.DefaultIfEmpty()
                          orderby p.Name, p.Sku
                          select new { p.Id, p.Sku, p.Name, Category = c == null ? null : c.Name, Unit = u == null ? null : u.Code, p.IsActive, p.BaseUnitId })
            .Skip(skip).Take(take).ToListAsync(cancellationToken);

        // The all-stores price now, for the list (base unit).
        var ids = rows.Select(r => r.Id).ToList();
        var prices = await PricesForAsync(tenantId, ids, cancellationToken);
        var defaultList = UniversalPOS.Application.Catalog.SeedIds.For(tenantId, "price-list:default");
        var now = DateTimeOffset.UtcNow;
        var breaks = (await PriceBreaksForAsync(tenantId, ids, cancellationToken)).Where(b => b.PriceListId == defaultList).ToLookup(b => b.ProductId);
        var units = breaks.Count == 0 ? new Dictionary<Guid, UnitWords>() : await UnitsAsync(tenantId, cancellationToken);
        decimal? InForce(Guid product, Guid? unit, Guid list) => prices.Where(x => x.ProductId == product && x.Price.PriceListId == list && x.Price.UnitId == unit
                && x.Price.EffectiveFrom <= now)
            .OrderByDescending(x => x.Price.EffectiveFrom).ThenByDescending(x => x.Price.CreatedAt).Select(x => x.Price.Amount).FirstOrDefault();
        BusinessArea? Keeper(Guid product) => query.Service is null ? null
            : query.Elsewhere?.Where(e => e.Value.Contains(product)).Select(e => (BusinessArea?)e.Key).FirstOrDefault() ?? query.Service;
        decimal? OwnPrice(Guid product, Guid? unit) => Keeper(product) is { } service ? InForce(product, unit, ServicePriceLists.IdOf(tenantId, service, null)) : null;
        var costs = (await db.StockBalances.AsNoTracking().Where(b => b.TenantId == tenantId && ids.Contains(b.ProductId) && b.AverageCost > 0)
            .Select(b => new CostRow(b.ProductId, b.Area, b.OnHand, b.AverageCost)).ToListAsync(cancellationToken)).ToLookup(b => b.ProductId);
        return (rows.ConvertAll(r =>
        {
            var own = OwnPrice(r.Id, r.BaseUnitId);
            var quantityPrices = breaks[r.Id].GroupBy(b => b.UnitId).OrderBy(g => g.Key == r.BaseUnitId ? 0 : 1).ThenBy(g => units.GetValueOrDefault(g.Key)?.Label, StringComparer.Ordinal)
                .SelectMany(g => PriceBreaks.InForce(g, now).Select(b => new PortalQuantityPrice(units.GetValueOrDefault(g.Key)?.Label ?? "?", b.MinQuantity.Value, (b.BundleTotal ?? b.Price).Amount, b.IsBundle)))
                .ToList();
            return new PortalProductRow(r.Id, r.Sku, r.Name, r.Category, r.Unit, r.IsActive, own ?? InForce(r.Id, r.BaseUnitId, defaultList), quantityPrices)
            {
                OwnPrice = own is not null,
                Cost = Cost(costs[r.Id].Where(c => c.Area == Keeper(r.Id)).ToList()) ?? Cost(costs[r.Id].ToList()), // a service without a cost of its own goes by the others
            };
        }), total);
    }

    private sealed record CostRow(Guid ProductId, BusinessArea Area, decimal OnHand, decimal AverageCost);

    /// <summary>The average over what is in stock; with nothing in stock the highest last known one, as on the Stock page.</summary>
    private static decimal? Cost(List<CostRow> rows)
    {
        var held = rows.Where(r => r.OnHand > 0).ToList();
        return held.Count > 0 ? Math.Round(held.Sum(r => r.OnHand * r.AverageCost) / held.Sum(r => r.OnHand), 4, MidpointRounding.AwayFromZero)
            : rows.Count > 0 ? rows.Max(r => r.AverageCost) : null;
    }

    /// <summary>The search, category and service filter, the same for products and stock.</summary>
    internal static IQueryable<CloudProductRecord> Matching(IQueryable<CloudProductRecord> products, PortalItemQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Search is { } search)
        {
            var like = "%" + search.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal)
                .Replace("_", "\\_", StringComparison.Ordinal) + "%";
            products = products.Where(p => EF.Functions.ILike(p.Name, like) || EF.Functions.ILike(p.Sku, like));
        }

        if (query.NoCategory)
        {
            products = products.Where(p => p.CategoryId == null);
        }
        else if (query.CategoryId is { } category)
        {
            products = products.Where(p => p.CategoryId == category);
        }

        return query.Only is { } only ? products.Where(p => only.Contains(p.Id)) : products;
    }

    public async Task<IReadOnlySet<Guid?>> UsedCategoriesAsync(Guid tenantId, IReadOnlyCollection<Guid>? only, CancellationToken cancellationToken = default) =>
        (await Matching(db.Products.AsNoTracking().Where(p => p.TenantId == tenantId), new PortalItemQuery(null, null, false, only))
            .Select(p => p.CategoryId).Distinct().ToListAsync(cancellationToken)).ToHashSet();

    public async Task<(string PayloadJson, long RowVersion)?> ProductAsync(Guid tenantId, Guid productId, CancellationToken cancellationToken = default)
    {
        var row = await db.MasterRecords.AsNoTracking()
            .Where(m => m.TenantId == tenantId && m.Kind == "product" && m.Id == productId && !EF.Functions.JsonExists(m.Payload, DeletedMark))
            .Select(m => new { m.Payload, m.RowVersion }).FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : (row.Payload, row.RowVersion);
    }

    public async Task<IReadOnlyList<PortalPrice>> PricesAsync(Guid tenantId, Guid productId, CancellationToken cancellationToken = default) =>
        (await PricesForAsync(tenantId, [productId], cancellationToken)).Select(x => x.Price).ToList();

    private async Task<List<(Guid ProductId, PortalPrice Price)>> PricesForAsync(Guid tenantId, List<Guid> productIds, CancellationToken ct)
    {
        var rows = await db.MasterRecords.AsNoTracking()
            .Where(m => m.TenantId == tenantId && (m.Kind == "price" || m.Kind == MasterDataApplier.ServicePrice) && m.ParentId != null && productIds.Contains(m.ParentId.Value))
            .Select(m => new { m.Id, ProductId = m.ParentId!.Value, m.Payload }).ToListAsync(ct);
        var result = new List<(Guid, PortalPrice)>();
        foreach (var r in rows)
        {
            using var doc = JsonDocument.Parse(r.Payload);
            var p = doc.RootElement;
            if (!Guid.TryParse(p.GetProperty("priceListId").GetString(), out var list) || !Guid.TryParse(p.GetProperty("unitId").GetString(), out var unit))
            {
                continue;
            }

            decimal? amount = p.TryGetProperty("amount", out var a) && a.ValueKind == JsonValueKind.Number
                              && !(p.TryGetProperty("usesDefault", out var u) && u.ValueKind == JsonValueKind.True)
                ? a.GetDecimal()
                : null;
            var created = p.TryGetProperty("createdAt", out var c) && c.TryGetDateTimeOffset(out var cd) ? cd : DateTimeOffset.MinValue;
            var from = p.TryGetProperty("effectiveFrom", out var e) && e.TryGetDateTimeOffset(out var ed) ? ed : created;
            result.Add((r.ProductId, new PortalPrice(r.Id, list, unit, amount, from, created)));
        }

        return result;
    }

    public async Task<IReadOnlyList<PriceBreak>> PriceBreaksAsync(Guid tenantId, Guid productId, CancellationToken cancellationToken = default) =>
        await PriceBreaksForAsync(tenantId, [productId], cancellationToken);

    private async Task<List<PriceBreak>> PriceBreaksForAsync(Guid tenantId, List<Guid> productIds, CancellationToken ct)
    {
        var rows = await db.MasterRecords.AsNoTracking()
            .Where(m => m.TenantId == tenantId && m.Kind == "price_breaks" && m.ParentId != null && productIds.Contains(m.ParentId.Value))
            .Select(m => new { ProductId = m.ParentId!.Value, m.Payload, m.UpdatedAt }).ToListAsync(ct);
        var result = new List<PriceBreak>();
        foreach (var r in rows)
        {
            using var doc = JsonDocument.Parse(r.Payload);
            var p = doc.RootElement;
            if (Id(p, "priceListId") is not { } list || Id(p, "unitId") is not { } unit || !p.TryGetProperty("rows", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var item in items.EnumerateArray())
            {
                if (Id(item, "id") is not { } id || !item.TryGetProperty("minQuantity", out var q) || q.ValueKind != JsonValueKind.Number || q.GetDecimal() <= 0)
                {
                    continue;
                }

                // The same reading as on the devices (MasterDataApplier): no price means the break ends.
                var price = item.TryGetProperty("price", out var a) && a.ValueKind == JsonValueKind.Number && a.GetDecimal() > 0 ? new Money(a.GetDecimal()) : (Money?)null;
                var created = item.TryGetProperty("createdAt", out var c) && c.TryGetDateTimeOffset(out var made) ? made.ToUniversalTime() : r.UpdatedAt.ToUniversalTime();
                var from = item.TryGetProperty("effectiveFrom", out var e) && e.TryGetDateTimeOffset(out var start) ? start.ToUniversalTime() : created;
                var bundle = price is null && item.TryGetProperty("bundleTotal", out var t) && t.ValueKind == JsonValueKind.Number && t.GetDecimal() > 0 ? new Money(t.GetDecimal()) : (Money?)null;
                result.Add(new PriceBreak(id, tenantId, list, r.ProductId, unit, new Quantity(q.GetDecimal()), price, from, created, null, bundle));
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<PortalNamed>> CategoriesAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        await db.Categories.AsNoTracking().Where(c => c.TenantId == tenantId).OrderBy(c => c.Name)
            .Select(c => new PortalNamed(c.Id, c.Name)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, UnitWords>> UnitsAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        await db.Units.AsNoTracking().Where(u => u.TenantId == tenantId).ToDictionaryAsync(u => u.Id, u => new UnitWords(u.Id, u.Code, u.Name, true), cancellationToken);

    public async Task<IReadOnlyList<PortalPriceList>> PriceListsAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var rows = await db.MasterRecords.AsNoTracking().Where(m => m.TenantId == tenantId && (m.Kind == "price_list" || m.Kind == MasterDataApplier.ServicePriceList))
            .Select(m => new { m.Id, m.Payload }).ToListAsync(cancellationToken);
        return rows.Select(r =>
        {
            using var doc = JsonDocument.Parse(r.Payload);
            var p = doc.RootElement;
            var name = p.TryGetProperty("name", out var n) ? n.GetString() ?? "?" : "?";
            Guid? store = p.TryGetProperty("branchId", out var b) && b.ValueKind == JsonValueKind.String && Guid.TryParse(b.GetString(), out var g) ? g : null;
            return new PortalPriceList(r.Id, name, store, Enum.TryParse<BusinessArea>(Text(p, "area"), out var area) && ServiceRules.IsOne(area) ? area : null);
        }).ToList();
    }

    public async Task<IReadOnlyList<PortalMasterRecord>> MasterAsync(Guid tenantId, string kind, CancellationToken cancellationToken = default)
    {
        var rows = await db.MasterRecords.AsNoTracking().Where(m => m.TenantId == tenantId && m.Kind == kind && !EF.Functions.JsonExists(m.Payload, DeletedMark))
            .Select(m => new { m.Id, m.RowVersion, m.Payload }).ToListAsync(cancellationToken);
        return rows.Select(r => new PortalMasterRecord(r.Id, r.RowVersion, r.Payload)).ToList();
    }

    public async Task<IReadOnlyList<PortalCounterSetup>> CounterSetupsAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        (await db.Database.SqlQuery<PortalCounterSetup>($"""
            SELECT DISTINCT ON (i.source_device_id) coalesce(d.device_name, 'a counter') AS device_name, i.occurred_at AS at, i.payload::text AS payload_json
            FROM sync.sync_inbox i LEFT JOIN identity.devices d ON d.id = i.source_device_id AND d.tenant_id = i.tenant_id
            WHERE i.tenant_id = {tenantId} AND i.event_type = {ServiceEvents.SettingsUpdated}
            ORDER BY i.source_device_id, i.occurred_at DESC, i.id DESC
            """).ToListAsync(cancellationToken)).OrderByDescending(s => s.At).ToList();

    public async Task<IReadOnlyList<PortalMasterRecord>> DeletedAsync(Guid tenantId, string kind, CancellationToken cancellationToken = default)
    {
        var rows = await db.MasterRecords.AsNoTracking().Where(m => m.TenantId == tenantId && m.Kind == kind && EF.Functions.JsonExists(m.Payload, DeletedMark))
            .Select(m => new { m.Id, m.RowVersion, m.Payload }).ToListAsync(cancellationToken);
        return rows.Select(r => new PortalMasterRecord(r.Id, r.RowVersion, r.Payload)).ToList();
    }

    public async Task<PortalMasterRecord?> MasterAsync(Guid tenantId, string kind, Guid id, CancellationToken cancellationToken = default) =>
        await db.MasterRecords.AsNoTracking().Where(m => m.TenantId == tenantId && m.Kind == kind && m.Id == id && !EF.Functions.JsonExists(m.Payload, DeletedMark))
            .Select(m => new { m.Id, m.RowVersion, m.Payload }).FirstOrDefaultAsync(cancellationToken) is { } r
            ? new PortalMasterRecord(r.Id, r.RowVersion, r.Payload)
            : null;

    public async Task<IReadOnlyList<PortalConflict>> ConflictsAsync(Guid tenantId, int max, CancellationToken cancellationToken = default)
    {
        var rows = await (from c in db.MasterConflicts.AsNoTracking().Where(c => c.TenantId == tenantId)
                          join m in db.MasterRecords.AsNoTracking() on new { c.TenantId, c.Kind, Id = c.RecordId } equals new { m.TenantId, m.Kind, m.Id } into ms
                          from m in ms.DefaultIfEmpty()
                          join d in db.Devices.AsNoTracking() on c.DeviceId equals d.Id into ds
                          from d in ds.DefaultIfEmpty()
                          orderby c.At descending
                          select new { c.At, c.Kind, c.RecordId, Server = m == null ? null : m.Payload, Device = d == null ? null : d.DeviceName, c.DeviceVersion,
                              c.ServerVersion, c.DevicePayload })
            .Take(max).ToListAsync(cancellationToken);
        return rows.Select(r => new PortalConflict(r.At, r.Kind, r.RecordId, NameOf(r.Server), r.Device, r.DeviceVersion, r.ServerVersion, r.DevicePayload))
            .ToList();
    }

    public Task<int> ActiveBranchesAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        db.Branches.CountAsync(b => b.TenantId == tenantId && b.Status == Domain.Organization.BranchStatus.Active, cancellationToken);

    public async Task<IReadOnlyList<PortalContactBalance>> BalancesAsync(Guid tenantId, string kind, Guid? contactId, CancellationToken cancellationToken = default) =>
        kind == "customer"
            ? await db.CustomerLedger.AsNoTracking().Where(l => l.TenantId == tenantId && (contactId == null || l.CustomerId == contactId))
                .GroupBy(l => new { l.CustomerId, l.BranchId })
                .Select(g => new PortalContactBalance(g.Key.CustomerId, g.Key.BranchId, g.Sum(l => l.Amount))).ToListAsync(cancellationToken)
            : await db.SupplierLedger.AsNoTracking().Where(l => l.TenantId == tenantId && (contactId == null || l.SupplierId == contactId))
                .GroupBy(l => new { l.SupplierId, l.BranchId })
                .Select(g => new PortalContactBalance(g.Key.SupplierId, g.Key.BranchId, g.Sum(l => l.Amount))).ToListAsync(cancellationToken);

    private static string? NameOf(string? payload)
    {
        if (payload is null)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(payload);
        var p = doc.RootElement;
        return p.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()
            : p.TryGetProperty("displayName", out var dn) && dn.ValueKind == JsonValueKind.String ? dn.GetString() : null;
    }

    public async Task<bool> SaveAsync(Guid tenantId, Guid userId, IReadOnlyList<PortalMasterWrite> writes, DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writes);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await WriteAsync(tenantId, userId, writes, at, cancellationToken))
        {
            return false; // the transaction is rolled back on dispose
        }

        await PortalChanges.NotifyAsync(db, tenantId, null, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> AddBranchAsync(Guid tenantId, Guid userId, PortalMasterWrite branch, IReadOnlyDictionary<string, bool> services, DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(branch);
        ArgumentNullException.ThrowIfNull(services);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await WriteAsync(tenantId, userId, [branch], at, cancellationToken))
        {
            return false; // the transaction is rolled back on dispose
        }

        db.StoreModules.AddRange(services.Select(s => new CloudStoreModuleRecord { TenantId = tenantId, BranchId = branch.Id, Module = s.Key, Enabled = s.Value, UpdatedAt = at }));
        await db.SaveChangesAsync(cancellationToken);
        await PortalChanges.NotifyAsync(db, tenantId, null, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<PortalUse> UseAsync(Guid tenantId, string kind, Guid id, CancellationToken cancellationToken = default)
    {
        var onHand = 0m;
        bool used;
        switch (kind)
        {
            case "product":
                onHand = await db.StockBalances.AsNoTracking().Where(b => b.TenantId == tenantId && b.ProductId == id).SumAsync(b => b.OnHand, cancellationToken);
                used = await db.StockMovements.AnyAsync(m => m.TenantId == tenantId && m.ProductId == id, cancellationToken)
                       || await db.SaleLines.AnyAsync(l => l.TenantId == tenantId && l.ProductId == id, cancellationToken)
                       || await db.SaleReturnLines.AnyAsync(l => l.TenantId == tenantId && l.ProductId == id, cancellationToken)
                       || await db.SerialEntries.AnyAsync(x => x.TenantId == tenantId && x.ProductId == id, cancellationToken);
                break;
            case "customer":
                used = await db.CustomerLedger.AnyAsync(l => l.TenantId == tenantId && l.CustomerId == id, cancellationToken)
                       || await db.Sales.AnyAsync(s => s.TenantId == tenantId && s.CustomerId == id, cancellationToken);
                break;
            case "supplier":
                used = await db.SupplierLedger.AnyAsync(l => l.TenantId == tenantId && l.SupplierId == id, cancellationToken);
                break;
            default:
                return new PortalUse(false); // no sale or stock record names a category or brand
        }

        // Whatever else a counter uploaded about it (an order, a recipe, a serial number, a record still waiting), besides the record itself.
        var like = "%" + id.ToString("D") + "%";
        return new PortalUse(used || (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM sync.sync_inbox WHERE tenant_id = {tenantId} AND NOT event_type = ANY ({OwnEvents}) AND payload::text LIKE {like}) AS "Value"
            """).ToListAsync(cancellationToken))[0], onHand);
    }

    public async Task<bool> DeleteAsync(Guid tenantId, Guid userId, PortalMasterWrite mark, bool erase, IReadOnlyList<PortalMasterWrite> first, DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mark);
        ArgumentNullException.ThrowIfNull(first);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        // No stock is filed while it is decided (the same lock as in reporting.file_stock_movement).
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended('stock:' || {tenantId}::text, 0))", cancellationToken);
        if ((erase && (await UseAsync(tenantId, mark.Kind, mark.Id, cancellationToken)).Used)
            || !await WriteAsync(tenantId, userId, [.. first, mark], at, cancellationToken))
        {
            return false;
        }

        var (kind, id) = (mark.Kind, mark.Id);
        if (!erase)
        {
            _ = kind switch
            {
                "product" => await db.Products.Where(x => x.TenantId == tenantId && x.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.DeletedAt, at), cancellationToken),
                "customer" => await db.Customers.Where(x => x.TenantId == tenantId && x.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.DeletedAt, at), cancellationToken),
                "supplier" => await db.Suppliers.Where(x => x.TenantId == tenantId && x.Id == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.DeletedAt, at), cancellationToken),
                _ => throw new InvalidOperationException("A " + kind + " is always deleted completely."),
            };
        }
        else
        {
            switch (kind)
            {
                case "product":
                    await db.MasterRecords.Where(m => m.TenantId == tenantId && (m.Kind == "price" || m.Kind == "price_breaks" || m.Kind == MasterDataApplier.ServicePrice) && m.ParentId == id)
                        .ExecuteDeleteAsync(cancellationToken);
                    await db.MasterRecords.Where(m => m.TenantId == tenantId && m.Kind == ProductPictures.Kind && m.Id == id).ExecuteDeleteAsync(cancellationToken);
                    await db.StockLevels.Where(l => l.TenantId == tenantId && l.ProductId == id).ExecuteDeleteAsync(cancellationToken);
                    await db.Products.Where(x => x.TenantId == tenantId && x.Id == id).ExecuteDeleteAsync(cancellationToken);
                    break;
                case "category":
                    await db.Categories.Where(x => x.TenantId == tenantId && x.Id == id).ExecuteDeleteAsync(cancellationToken);
                    break;
                case "customer":
                    await db.Customers.Where(x => x.TenantId == tenantId && x.Id == id).ExecuteDeleteAsync(cancellationToken);
                    break;
                case "supplier":
                    await db.Suppliers.Where(x => x.TenantId == tenantId && x.Id == id).ExecuteDeleteAsync(cancellationToken);
                    break;
            }

            // Older copies of it: edits that lost, and for people also the details in what the counters uploaded.
            await db.MasterConflicts.Where(c => c.TenantId == tenantId && c.Kind == kind && c.RecordId == id).ExecuteDeleteAsync(cancellationToken);
            if (kind is "customer" or "supplier")
            {
                var saved = kind == "customer" ? CustomerEvents.CustomerSaved : PurchasingEvents.SupplierSaved;
                await db.SyncInbox.Where(e => e.TenantId == tenantId && e.EventType == saved && e.AggregateId == id && e.ProcessingStatus == CloudInboxProcessing.Processed)
                    .ExecuteUpdateAsync(u => u.SetProperty(e => e.Payload, "{}"), cancellationToken);
            }
        }

        await PortalChanges.NotifyAsync(db, tenantId, null, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>What the devices upload when the record itself, its prices or its low-stock level are set; that is not using it.</summary>
    private static readonly string[] OwnEvents =
    [
        CatalogEvents.ProductCreated, CatalogEvents.ProductUpdated, CatalogEvents.PriceSet, SalesEvents.PriceBreaksSet, InventoryEvents.ReorderLevelSet,
        CustomerEvents.CustomerSaved, PurchasingEvents.SupplierSaved,
    ];

    private async Task<bool> WriteAsync(Guid tenantId, Guid userId, IReadOnlyList<PortalMasterWrite> writes, DateTimeOffset at, CancellationToken cancellationToken)
    {
        foreach (var w in writes)
        {
            int changed;
            if (w.ExpectedVersion == 0)
            {
                changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO sync.master_records (tenant_id, kind, id, parent_id, row_version, payload, updated_at, origin, origin_user_id)
                    VALUES ({tenantId}, {w.Kind}, {w.Id}, {w.ParentId}, {w.NewVersion}, {w.PayloadJson}::jsonb, {at}, 'portal', {userId})
                    ON CONFLICT (tenant_id, kind, id) DO NOTHING
                    """, cancellationToken);
                if (changed == 0 && w.Kind is "price_list" or MasterDataApplier.ServicePriceList or "unit")
                {
                    continue; // made meanwhile by a device: same id, same list or unit
                }
            }
            else
            {
                changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE sync.master_records SET row_version = {w.NewVersion}, payload = {w.PayloadJson}::jsonb, seq = nextval('sync.master_seq'),
                        updated_at = {at}, origin = 'portal', origin_device_id = NULL, origin_user_id = {userId}
                    WHERE tenant_id = {tenantId} AND kind = {w.Kind} AND id = {w.Id} AND row_version = {w.ExpectedVersion}
                    """, cancellationToken);
            }

            if (changed != 1)
            {
                return false;
            }

            if (w.Kind == "branch")
            {
                using var doc = JsonDocument.Parse(w.PayloadJson);
                var p = doc.RootElement;
                await CloudInboxProcessing.SaveStoreAsync(db, new CloudStoreRow(w.Id, tenantId, Text(p, "code") ?? string.Empty, Text(p, "name") ?? string.Empty,
                    Text(p, "address"), Text(p, "timeZone") ?? Domain.Organization.BusinessProfile.DefaultTimeZone, Text(p, "status") != "Inactive", w.NewVersion, at),
                    cancellationToken);
            }
            else if (w.Kind is "customer" or "supplier")
            {
                using var doc = JsonDocument.Parse(w.PayloadJson);
                var p = doc.RootElement;
                await CloudInboxProcessing.UpsertMasterAsync(db, new CloudMasterRow(w.Kind, w.Id, tenantId, w.NewVersion, Text(p, "code") ?? string.Empty,
                    Text(p, "name") ?? string.Empty, Text(p, "phone"), Text(p, "status"), null, null,
                    p.TryGetProperty("creditLimit", out var limit) && limit.ValueKind == JsonValueKind.Number ? limit.GetDecimal() : 0,
                    p.TryGetProperty("termsDays", out var terms) && terms.ValueKind == JsonValueKind.Number ? terms.GetInt32() : 0, true), cancellationToken);
            }
            else if (w.Kind is "product" or "category" or "unit")
            {
                using var doc = JsonDocument.Parse(w.PayloadJson);
                var p = doc.RootElement;
                await CloudInboxProcessing.UpsertMasterAsync(db, new CloudMasterRow(w.Kind, w.Id, tenantId, w.NewVersion, Text(p, "sku") ?? Text(p, "code") ?? string.Empty,
                    Text(p, "name") ?? string.Empty, Text(p, "type"), null, Id(p, "baseUnitId"), Id(p, "categoryId"), 0, 0,
                    !p.TryGetProperty("isActive", out var a) || a.ValueKind != JsonValueKind.False), cancellationToken);
            }
        }

        return true;
    }

    private static string? Text(JsonElement p, string name) => p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static Guid? Id(JsonElement p, string name) => Guid.TryParse(Text(p, name), out var g) ? g : null;
}

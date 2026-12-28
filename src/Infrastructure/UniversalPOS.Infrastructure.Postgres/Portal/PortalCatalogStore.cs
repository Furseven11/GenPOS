using UniversalPOS.Infrastructure.Postgres.Persistence.Records;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Sync;

namespace UniversalPOS.Infrastructure.Postgres.Portal;

/// <summary>Portal side of the master store (Sprint 10 Step 3). Every query and write is limited to the caller's business.</summary>
internal sealed class PortalCatalogStore(CloudDbContext db) : IPortalCatalogStore
{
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
        return (rows.Select(r => new PortalProductRow(r.Id, r.Sku, r.Name, r.Category, r.Unit, r.IsActive,
            prices.Where(x => x.ProductId == r.Id && x.Price.PriceListId == defaultList && x.Price.UnitId == r.BaseUnitId && x.Price.EffectiveFrom <= now)
                .OrderByDescending(x => x.Price.EffectiveFrom).ThenByDescending(x => x.Price.CreatedAt).Select(x => x.Price.Amount).FirstOrDefault()))
            .ToList(), total);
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
            .Where(m => m.TenantId == tenantId && m.Kind == "product" && m.Id == productId)
            .Select(m => new { m.Payload, m.RowVersion }).FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : (row.Payload, row.RowVersion);
    }

    public async Task<IReadOnlyList<PortalPrice>> PricesAsync(Guid tenantId, Guid productId, CancellationToken cancellationToken = default) =>
        (await PricesForAsync(tenantId, [productId], cancellationToken)).Select(x => x.Price).ToList();

    private async Task<List<(Guid ProductId, PortalPrice Price)>> PricesForAsync(Guid tenantId, List<Guid> productIds, CancellationToken ct)
    {
        var rows = await db.MasterRecords.AsNoTracking()
            .Where(m => m.TenantId == tenantId && m.Kind == "price" && m.ParentId != null && productIds.Contains(m.ParentId.Value))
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

    public async Task<IReadOnlyList<PortalNamed>> CategoriesAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        await db.Categories.AsNoTracking().Where(c => c.TenantId == tenantId).OrderBy(c => c.Name)
            .Select(c => new PortalNamed(c.Id, c.Name)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, string>> UnitsAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        await db.Units.AsNoTracking().Where(u => u.TenantId == tenantId).ToDictionaryAsync(u => u.Id, u => u.Code, cancellationToken);

    public async Task<IReadOnlyList<PortalPriceList>> PriceListsAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var rows = await db.MasterRecords.AsNoTracking().Where(m => m.TenantId == tenantId && m.Kind == "price_list")
            .Select(m => new { m.Id, m.Payload }).ToListAsync(cancellationToken);
        return rows.Select(r =>
        {
            using var doc = JsonDocument.Parse(r.Payload);
            var p = doc.RootElement;
            var name = p.TryGetProperty("name", out var n) ? n.GetString() ?? "?" : "?";
            Guid? store = p.TryGetProperty("branchId", out var b) && b.ValueKind == JsonValueKind.String && Guid.TryParse(b.GetString(), out var g) ? g : null;
            return new PortalPriceList(r.Id, name, store);
        }).ToList();
    }

    public async Task<IReadOnlyList<PortalMasterRecord>> MasterAsync(Guid tenantId, string kind, CancellationToken cancellationToken = default)
    {
        var rows = await db.MasterRecords.AsNoTracking().Where(m => m.TenantId == tenantId && m.Kind == kind)
            .Select(m => new { m.Id, m.RowVersion, m.Payload }).ToListAsync(cancellationToken);
        return rows.Select(r => new PortalMasterRecord(r.Id, r.RowVersion, r.Payload)).ToList();
    }

    public async Task<PortalMasterRecord?> MasterAsync(Guid tenantId, string kind, Guid id, CancellationToken cancellationToken = default) =>
        await db.MasterRecords.AsNoTracking().Where(m => m.TenantId == tenantId && m.Kind == kind && m.Id == id)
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
                if (changed == 0 && w.Kind == "price_list")
                {
                    continue; // made meanwhile by a device: same id, same list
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
                return false; // the transaction is rolled back on dispose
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
            else if (w.Kind is "product" or "category")
            {
                using var doc = JsonDocument.Parse(w.PayloadJson);
                var p = doc.RootElement;
                await CloudInboxProcessing.UpsertMasterAsync(db, new CloudMasterRow(w.Kind, w.Id, tenantId, w.NewVersion, Text(p, "sku") ?? string.Empty,
                    Text(p, "name") ?? string.Empty, Text(p, "type"), null, Id(p, "baseUnitId"), Id(p, "categoryId"), 0, 0,
                    !p.TryGetProperty("isActive", out var a) || a.ValueKind != JsonValueKind.False), cancellationToken);
            }
        }

        await PortalChanges.NotifyAsync(db, tenantId, null, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return true;
    }

    private static string? Text(JsonElement p, string name) => p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static Guid? Id(JsonElement p, string name) => Guid.TryParse(Text(p, name), out var g) ? g : null;
}

using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Licensing;
using UniversalPOS.Infrastructure.Postgres.Persistence;
using UniversalPOS.Infrastructure.Postgres.Persistence.Records;

namespace UniversalPOS.Infrastructure.Postgres.Portal;

/// <summary>Portal report tabs. Every query filters on the tenant passed by the caller (from the signed-in user).</summary>
internal sealed class PortalReportQueries(CloudDbContext db) : IPortalReportQueries
{
    private static readonly string[] FoldedKinds = [GadgetEvents.Job, GadgetEvents.Reservation, GadgetEvents.Installment];
    private static readonly string[] SoldTypes = [nameof(SerialEntryType.Sold), nameof(SerialEntryType.GivenAsReplacement)];
    private static readonly string[] InTypes = [nameof(SerialEntryType.Received), nameof(SerialEntryType.Registered), nameof(SerialEntryType.TransferIn)];

    public async Task<IReadOnlyList<PortalStoreEvent>> StoreEventsAsync(Guid tenantId, Guid? storeId, DateTimeOffset sinceUtc,
        CancellationToken cancellationToken = default) =>
        await (from x in db.StoreEvents.AsNoTracking()
            join b in db.Branches.AsNoTracking() on x.BranchId equals b.Id
            where x.TenantId == tenantId && (storeId == null || x.BranchId == storeId) && FoldedKinds.Contains(x.Kind)
                  && db.StoreEvents.Any(s => s.TenantId == tenantId && s.Kind == x.Kind && s.AggregateId == x.AggregateId && s.ReceivedAt >= sinceUtc)
            orderby x.Seq
            select new PortalStoreEvent(b.Name, x.Kind, x.AggregateId, x.Payload)).ToListAsync(cancellationToken);

    public async Task<IReadOnlySet<string>> ModulesWithRecordsAsync(Guid tenantId, IReadOnlyCollection<string> modules, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var sales = db.Sales.AsNoTracking().Where(s => s.TenantId == tenantId && s.VoidedAt == null);
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            var any = module switch
            {
                PlanFeatures.Store => await sales.AnyAsync(s => s.OrderType == null || s.OrderType == "None", cancellationToken),
                PlanFeatures.Food => await sales.AnyAsync(s => s.OrderType != null && s.OrderType != "None" && s.OrderCode == null, cancellationToken),
                PlanFeatures.FastFood => await sales.AnyAsync(s => s.OrderCode != null, cancellationToken),
                // What was sold on the Sell till counts under the Store once gadgets are gone; units and jobs have no other report.
                PlanFeatures.Gadgets => await db.SerialEntries.AsNoTracking().AnyAsync(x => x.TenantId == tenantId, cancellationToken)
                    || await db.StoreEvents.AsNoTracking().AnyAsync(x => x.TenantId == tenantId && FoldedKinds.Contains(x.Kind), cancellationToken),
                PlanFeatures.EServices => await db.Services.AsNoTracking().AnyAsync(s => s.TenantId == tenantId && s.VoidedAt == null, cancellationToken),
                _ => false,
            };
            if (any)
            {
                found.Add(module);
            }
        }

        return found;
    }

    public async Task<IReadOnlyList<PortalSalespersonTotal>> SalespeopleAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        var rows = await (from x in db.SaleSalespeople.AsNoTracking()
            join s in db.Sales.AsNoTracking() on x.SaleId equals s.Id
            where x.TenantId == tenantId && s.TenantId == tenantId && (storeId == null || x.BranchId == storeId) && x.OccurredAt >= fromUtc
                  && x.OccurredAt < toUtc && s.VoidedAt == null
            group x by x.UserId into g
            select new { g.Key, Name = g.Max(x => x.Name), Sales = g.Count(), Quantity = g.Sum(x => x.Quantity), Amount = g.Sum(x => x.Amount) })
            .ToListAsync(cancellationToken);
        return rows.OrderByDescending(r => r.Amount).Select(r => new PortalSalespersonTotal(r.Key, r.Name!, r.Sales, r.Quantity, r.Amount)).ToList();
    }

    public async Task<IReadOnlyList<CloudSerialEntry>> SuspectSerialsAsync(Guid tenantId, int maxUnits, CancellationToken cancellationToken = default)
    {
        var units = db.SerialEntries.AsNoTracking().Where(x => x.TenantId == tenantId).GroupBy(x => new { x.ProductId, x.Serial })
            .Where(g => g.Count(x => SoldTypes.Contains(x.Type)) > 1
                || (g.Any(x => SoldTypes.Contains(x.Type)) && !g.Any(x => InTypes.Contains(x.Type))))
            .OrderByDescending(g => g.Max(x => x.OccurredAt)).Select(g => g.Key).Take(maxUnits);
        return await Sync.CloudGadgetStore.ReadAsync(db, from x in db.SerialEntries.AsNoTracking()
            join u in units on new { x.ProductId, x.Serial } equals new { u.ProductId, u.Serial }
            where x.TenantId == tenantId
            select x, cancellationToken);
    }

    public Task<IReadOnlyList<CloudSerialEntry>> SerialAsync(Guid tenantId, string serial, CancellationToken cancellationToken = default) =>
        new Sync.CloudGadgetStore(db).SerialEntriesAsync(tenantId, serial, cancellationToken);

    public async Task<IReadOnlyList<PortalTransferEvent>> TransfersAsync(Guid tenantId, Guid? storeId, DateTimeOffset sinceUtc,
        CancellationToken cancellationToken = default) =>
        await db.TransferEvents.AsNoTracking()
            .Where(x => x.TenantId == tenantId && (storeId == null || x.FromBranchId == storeId || x.ToBranchId == storeId)
                        && db.TransferEvents.Any(s => s.TenantId == tenantId && s.Id == x.TransferId && s.OccurredAt >= sinceUtc))
            .OrderBy(x => x.Seq)
            .Select(x => new PortalTransferEvent(x.Seq, x.TransferId, x.Kind, x.Payload))
            .ToListAsync(cancellationToken);

    public async Task<PortalMoneyTotals> MoneyAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc, DateOnly fromDay,
        DateOnly toDayExclusive, CancellationToken cancellationToken = default)
    {
        var sales = await db.Sales.AsNoTracking()
            .Where(s => s.TenantId == tenantId && (storeId == null || s.BranchId == storeId) && s.OccurredAt >= fromUtc && s.OccurredAt < toUtc
                        && s.VoidedAt == null)
            .GroupBy(_ => 1)
            .Select(g => new { Total = g.Sum(s => s.Total), Vat = g.Sum(s => s.Vat), Cost = g.Sum(s => s.CostTotal), Commission = g.Sum(s => s.ChannelCommission) })
            .FirstOrDefaultAsync(cancellationToken);
        var returns = await db.SaleReturns.AsNoTracking()
            .Where(r => r.TenantId == tenantId && (storeId == null || r.BranchId == storeId) && r.OccurredAt >= fromUtc && r.OccurredAt < toUtc)
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), Total = g.Sum(r => r.Total), Vat = g.Sum(r => r.Vat), Cost = g.Sum(r => r.CostTotal) })
            .FirstOrDefaultAsync(cancellationToken);
        var expenses = await db.Expenses.AsNoTracking()
            .Where(x => x.TenantId == tenantId && (storeId == null || x.BranchId == storeId) && x.SpentOn >= fromDay && x.SpentOn < toDayExclusive
                        && x.VoidedAt == null)
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), Total = g.Sum(x => x.Amount) })
            .FirstOrDefaultAsync(cancellationToken);
        return new PortalMoneyTotals(sales?.Total ?? 0, sales?.Vat ?? 0, sales?.Cost ?? 0, returns?.Count ?? 0, returns?.Total ?? 0,
            returns?.Vat ?? 0, returns?.Cost ?? 0, expenses?.Count ?? 0, expenses?.Total ?? 0, sales?.Commission ?? 0);
    }

    public async Task<IReadOnlyList<PortalPaymentTotal>> PaymentsAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default) =>
        await (from p in db.SalePayments.AsNoTracking()
               join s in db.Sales.AsNoTracking() on p.SaleId equals s.Id
               where p.TenantId == tenantId && s.TenantId == tenantId && (storeId == null || p.BranchId == storeId)
                     && s.OccurredAt >= fromUtc && s.OccurredAt < toUtc && s.VoidedAt == null
               group p by p.MethodName into g
               orderby g.Sum(x => x.Amount) descending
               select new PortalPaymentTotal(g.Key, g.Select(x => x.SaleId).Distinct().Count(), g.Sum(x => x.Amount)))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<PortalZRow>> ZReadingsAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc, int max,
        CancellationToken cancellationToken = default) =>
        await (from z in db.ZReadings.AsNoTracking()
               join b in db.Branches.AsNoTracking() on z.BranchId equals b.Id
               join d in db.Devices.AsNoTracking() on z.DeviceId equals d.Id into ds
               from d in ds.DefaultIfEmpty()
               where z.TenantId == tenantId && b.TenantId == tenantId && (storeId == null || z.BranchId == storeId)
                     && z.OccurredAt >= fromUtc && z.OccurredAt < toUtc
               orderby z.OccurredAt descending
               select new PortalZRow(b.Name, d == null ? "?" : d.DeviceName, z.ZCounter, z.BusinessDate, z.Net, z.PreviousGrandTotal,
                   z.PresentGrandTotal, z.OccurredAt))
            .Take(Math.Clamp(max, 1, 1000))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<PortalStockRow>> StockAsync(Guid tenantId, Guid? storeId, CancellationToken cancellationToken = default)
    {
        var onHand = await db.StockMovements.AsNoTracking()
            .Where(m => m.TenantId == tenantId && (storeId == null || m.BranchId == storeId))
            .GroupBy(m => new { m.BranchId, m.ProductId, m.Area })
            .Select(g => new { g.Key.BranchId, g.Key.ProductId, g.Key.Area, OnHand = g.Sum(m => m.QuantityDelta), Last = g.Max(m => (DateTimeOffset?)m.OccurredAt) })
            .ToListAsync(cancellationToken);
        var levels = await db.StockLevels.AsNoTracking()
            .Where(l => l.TenantId == tenantId && (storeId == null || l.BranchId == storeId) && l.ReorderLevel > 0)
            .Select(l => new { l.BranchId, l.ProductId, l.Area, l.ReorderLevel })
            .ToListAsync(cancellationToken);
        var products = await (from p in db.Products.AsNoTracking()
                              join u in db.Units.AsNoTracking() on p.BaseUnitId equals u.Id into us
                              from u in us.DefaultIfEmpty()
                              where p.TenantId == tenantId && p.Type == "Stock"
                              select new { p.Id, p.Sku, p.Name, p.IsActive, Unit = u == null ? null : u.Code })
            .ToDictionaryAsync(p => p.Id, cancellationToken);
        var stores = await db.Branches.AsNoTracking().Where(b => b.TenantId == tenantId && (storeId == null || b.Id == storeId))
            .Select(b => new { b.Id, b.Name }) // no other column: a support visit may not read them
            .ToDictionaryAsync(b => b.Id, b => b.Name, cancellationToken);

        var keys = onHand.Select(o => (o.BranchId, o.ProductId, o.Area)).Union(levels.Select(l => (l.BranchId, l.ProductId, l.Area))).Distinct();
        var rows = new List<PortalStockRow>();
        foreach (var (branch, product, area) in keys)
        {
            if (!stores.TryGetValue(branch, out var storeName) || !products.TryGetValue(product, out var p) || !p.IsActive)
            {
                continue;
            }

            var o = onHand.FirstOrDefault(x => x.BranchId == branch && x.ProductId == product && x.Area == area);
            var l = levels.FirstOrDefault(x => x.BranchId == branch && x.ProductId == product && x.Area == area);
            rows.Add(new PortalStockRow(branch, storeName, product, p.Sku, p.Name, p.Unit, o?.OnHand ?? 0, l?.ReorderLevel ?? 0, o?.Last) { Service = area });
        }

        return rows.OrderBy(r => r.StoreName).ThenBy(r => r.Name).ThenBy(r => r.Service).ToList();
    }

    public async Task<(IReadOnlyList<PortalParty> Parties, IReadOnlyList<PortalLedgerLine> Lines)> LedgerAsync(Guid tenantId, string kind,
        Guid? storeId, CancellationToken cancellationToken = default)
    {
        if (kind == "customer")
        {
            var parties = await db.Customers.AsNoTracking().Where(c => c.TenantId == tenantId)
                .Select(c => new PortalParty(c.Id, c.Code, c.Name, c.CreditLimit, c.TermsDays, c.Status)).ToListAsync(cancellationToken);
            var lines = await db.CustomerLedger.AsNoTracking()
                .Where(l => l.TenantId == tenantId && (storeId == null || l.BranchId == storeId))
                .OrderBy(l => l.OccurredAt)
                .Select(l => new PortalLedgerLine(l.CustomerId, l.Amount, l.DueDate, l.OccurredAt)).ToListAsync(cancellationToken);
            return (parties, lines);
        }

        var suppliers = await db.Suppliers.AsNoTracking().Where(s => s.TenantId == tenantId)
            .Select(s => new PortalParty(s.Id, s.Code, s.Name, 0, s.TermsDays, s.Status)).ToListAsync(cancellationToken);
        var supplierLines = await db.SupplierLedger.AsNoTracking()
            .Where(l => l.TenantId == tenantId && (storeId == null || l.BranchId == storeId))
            .OrderBy(l => l.OccurredAt)
            .Select(l => new PortalLedgerLine(l.SupplierId, l.Amount, l.DueDate, l.OccurredAt)).ToListAsync(cancellationToken);
        return (suppliers, supplierLines);
    }

    public async Task<IReadOnlyList<PortalServiceTotal>> ServicesAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default) =>
        await db.Services.AsNoTracking()
            .Where(s => s.TenantId == tenantId && (storeId == null || s.BranchId == storeId) && s.OccurredAt >= fromUtc && s.OccurredAt < toUtc
                        && s.VoidedAt == null)
            .GroupBy(s => new { s.Kind, s.ProviderName })
            .Select(g => new { g.Key.Kind, g.Key.ProviderName, Count = g.Count(), Amount = g.Sum(s => s.Amount), Fee = g.Sum(s => s.Fee),
                Commission = g.Sum(s => s.Commission) })
            .OrderBy(s => s.Kind).ThenByDescending(s => s.Amount)
            .Select(s => new PortalServiceTotal(s.Kind, s.ProviderName, s.Count, s.Amount, s.Fee, s.Commission))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<PortalExpenseTotal>> ExpensesAsync(Guid tenantId, Guid? storeId, DateOnly fromDay, DateOnly toDayExclusive,
        CancellationToken cancellationToken = default) =>
        await db.Expenses.AsNoTracking()
            .Where(x => x.TenantId == tenantId && (storeId == null || x.BranchId == storeId) && x.SpentOn >= fromDay && x.SpentOn < toDayExclusive
                        && x.VoidedAt == null)
            .GroupBy(x => x.CategoryName)
            .Select(g => new { g.Key, Count = g.Count(), Amount = g.Sum(x => x.Amount) })
            .OrderByDescending(x => x.Amount)
            .Select(x => new PortalExpenseTotal(x.Key, x.Count, x.Amount))
            .ToListAsync(cancellationToken);

    private sealed record ProductAreaRow(Guid Id, string? Areas, string? Type, string? SerialTracking, string? SoldAt);

    public async Task<IReadOnlyList<PortalProductArea>> ProductAreasAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        (await db.Database.SqlQuery<ProductAreaRow>($"""
            SELECT id, payload->>'areas' AS areas, payload->>'type' AS type, payload->>'serialTracking' AS serial_tracking,
                payload->>'soldAt' AS sold_at
            FROM sync.master_records WHERE tenant_id = {tenantId} AND kind = 'product'
            """).ToListAsync(cancellationToken)).Select(r => new PortalProductArea(r.Id, r.Areas, r.Type, r.SerialTracking)
        {
            SoldAt = r.SoldAt is null ? [] : JsonSerializer.Deserialize<Guid[]>(r.SoldAt) ?? [],
        }).ToList();

    public async Task<(int Sales, IReadOnlyList<PortalSoldProduct> Products)> SoldAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc,
        DateTimeOffset toUtc, PortalSoldBy by, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(by);
        var sales = SoldBy(by, db.Sales.AsNoTracking().Where(s => s.TenantId == tenantId && s.VoidedAt == null));
        var sold = from l in db.SaleLines.AsNoTracking()
                   join s in sales on l.SaleId equals s.Id
                   where l.TenantId == tenantId && (storeId == null || s.BranchId == storeId) && s.OccurredAt >= fromUtc && s.OccurredAt < toUtc
                   select new { s.BranchId, l.SaleId, l.ProductId, l.Sku, l.Name, l.Quantity, l.Net, l.Vat, l.Cost };
        var returned = from l in db.SaleReturnLines.AsNoTracking()
                       join r in db.SaleReturns.AsNoTracking() on l.ReturnId equals r.Id
                       join s in sales on r.SaleId equals s.Id
                       where l.TenantId == tenantId && r.TenantId == tenantId && (storeId == null || r.BranchId == storeId)
                             && r.OccurredAt >= fromUtc && r.OccurredAt < toUtc
                       select new { s.BranchId, l.ProductId, l.Sku, l.Quantity, l.Net, l.Vat, l.Cost };
        if (by.Business is BusinessArea.Store or BusinessArea.Gadgets)
        {
            var split = by.SplitStores;
            var products = by.GadgetProducts;
            var wanted = by.Business == BusinessArea.Gadgets;
            sold = sold.Where(x => !split.Contains(x.BranchId) || products.Contains(x.ProductId) == wanted);
            returned = returned.Where(x => !split.Contains(x.BranchId) || products.Contains(x.ProductId) == wanted);
        }

        var count = await sold.Select(x => x.SaleId).Distinct().CountAsync(cancellationToken);
        var plus = await sold.GroupBy(x => x.ProductId)
            .Select(g => new { g.Key, Sku = g.Max(x => x.Sku), Name = g.Max(x => x.Name), Quantity = g.Sum(x => x.Quantity), Net = g.Sum(x => x.Net),
                Vat = g.Sum(x => x.Vat), Cost = g.Sum(x => x.Cost) })
            .ToListAsync(cancellationToken);
        var minus = await returned.GroupBy(x => x.ProductId)
            .Select(g => new { g.Key, Sku = g.Max(x => x.Sku), Quantity = g.Sum(x => x.Quantity), Net = g.Sum(x => x.Net), Vat = g.Sum(x => x.Vat),
                Cost = g.Sum(x => x.Cost) })
            .ToListAsync(cancellationToken);

        // A return line carries no name, and its product may not have been sold in this period.
        var known = plus.Select(p => p.Key).ToHashSet();
        var missing = minus.Where(m => !known.Contains(m.Key)).Select(m => m.Key).ToArray();
        var names = missing.Length == 0 ? [] : await db.Products.IgnoreQueryFilters().AsNoTracking().Where(p => p.TenantId == tenantId && missing.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Name, cancellationToken);
        var rows = plus.Select(p => new PortalSoldProduct(p.Key, p.Sku!, p.Name!, p.Quantity, p.Net, p.Vat, p.Cost))
            .Concat(minus.Select(m => new PortalSoldProduct(m.Key, m.Sku!, names.GetValueOrDefault(m.Key) ?? m.Sku!, -m.Quantity, -m.Net, -m.Vat, -m.Cost)))
            .GroupBy(r => r.ProductId)
            .Select(g => g.First() with { Quantity = g.Sum(r => r.Quantity), Net = g.Sum(r => r.Net), Vat = g.Sum(r => r.Vat), Cost = g.Sum(r => r.Cost) })
            .OrderByDescending(r => r.Net).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return (count, rows);
    }

    public async Task<(IReadOnlyList<PortalProfitDay> Days, IReadOnlyList<PortalExpenseDay> Expenses)> ProfitDaysAsync(Guid tenantId, Guid? storeId,
        DateTimeOffset fromUtc, DateTimeOffset toUtc, DateOnly fromDay, DateOnly toDayExclusive, TimeZoneInfo zone, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var (from, to) = (fromUtc.ToUniversalTime(), toUtc.ToUniversalTime());
        // The kind of a sale is decided here the same way as in SoldBy; a return goes by its sale.
        var days = await db.Database.SqlQuery<PortalProfitDay>($"""
            WITH money AS (
                SELECT s.branch_id, s.device_id, s.order_code, s.order_type, s.occurred_at, s.total AS net, s.vat, s.cost_total AS cost,
                       s.channel_commission, 0::numeric AS service_commission
                FROM reporting.sales s
                WHERE s.tenant_id = {tenantId} AND ({storeId}::uuid IS NULL OR s.branch_id = {storeId}) AND s.voided_at IS NULL
                  AND s.occurred_at >= {from} AND s.occurred_at < {to}
                UNION ALL
                SELECT r.branch_id, r.device_id, s.order_code, s.order_type, r.occurred_at, -r.total, -r.vat, -r.cost_total, 0, 0
                FROM reporting.sale_returns r LEFT JOIN reporting.sales s ON s.tenant_id = r.tenant_id AND s.id = r.sale_id
                WHERE r.tenant_id = {tenantId} AND ({storeId}::uuid IS NULL OR r.branch_id = {storeId})
                  AND r.occurred_at >= {from} AND r.occurred_at < {to}
                UNION ALL
                SELECT v.branch_id, v.device_id, NULL, NULL, v.occurred_at, 0, 0, 0, 0, v.commission
                FROM reporting.services v
                WHERE v.tenant_id = {tenantId} AND ({storeId}::uuid IS NULL OR v.branch_id = {storeId}) AND v.voided_at IS NULL
                  AND v.occurred_at >= {from} AND v.occurred_at < {to})
            SELECT branch_id, device_id,
                   CASE WHEN order_code IS NOT NULL THEN 2 WHEN order_type IS NOT NULL AND order_type <> 'None' THEN 1 ELSE 0 END AS kind,
                   (occurred_at AT TIME ZONE {zone.Id})::date AS day, sum(net) AS net, sum(vat) AS vat, sum(cost) AS cost,
                   sum(channel_commission) AS channel_commission, sum(service_commission) AS service_commission
            FROM money GROUP BY 1, 2, 3, 4
            """).ToListAsync(cancellationToken);
        var expenses = await db.Expenses.AsNoTracking()
            .Where(x => x.TenantId == tenantId && (storeId == null || x.BranchId == storeId) && x.SpentOn >= fromDay && x.SpentOn < toDayExclusive
                        && x.VoidedAt == null)
            .GroupBy(x => new { x.BranchId, x.SpentOn })
            .Select(g => new PortalExpenseDay(g.Key.BranchId, g.Key.SpentOn, g.Sum(x => x.Amount)))
            .ToListAsync(cancellationToken);
        return (days, expenses);
    }

    public async Task<IReadOnlyList<PortalProfitLine>> ProfitLinesAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        var (from, to) = (fromUtc.ToUniversalTime(), toUtc.ToUniversalTime());
        return await db.Database.SqlQuery<PortalProfitLine>($"""
            WITH lines AS (
                SELECT s.branch_id, s.device_id, s.order_code, s.order_type, l.product_id, l.sku, l.name, l.quantity, l.net, l.vat, l.cost
                FROM reporting.sales s JOIN reporting.sale_lines l ON l.tenant_id = s.tenant_id AND l.sale_id = s.id
                WHERE s.tenant_id = {tenantId} AND ({storeId}::uuid IS NULL OR s.branch_id = {storeId}) AND s.voided_at IS NULL
                  AND s.occurred_at >= {from} AND s.occurred_at < {to}
                UNION ALL
                SELECT r.branch_id, r.device_id, s.order_code, s.order_type, l.product_id, l.sku, NULL, -l.quantity, -l.net, -l.vat, -l.cost
                FROM reporting.sale_returns r JOIN reporting.sale_return_lines l ON l.tenant_id = r.tenant_id AND l.return_id = r.id
                LEFT JOIN reporting.sales s ON s.tenant_id = r.tenant_id AND s.id = r.sale_id
                WHERE r.tenant_id = {tenantId} AND ({storeId}::uuid IS NULL OR r.branch_id = {storeId})
                  AND r.occurred_at >= {from} AND r.occurred_at < {to}),
            sums AS (
                SELECT branch_id, device_id,
                       CASE WHEN order_code IS NOT NULL THEN 2 WHEN order_type IS NOT NULL AND order_type <> 'None' THEN 1 ELSE 0 END AS kind,
                       product_id, max(sku) AS sku, max(name) AS name, sum(net) AS net, sum(vat) AS vat, sum(cost) AS cost,
                       coalesce(sum(quantity) FILTER (WHERE cost = 0 AND net <> 0), 0) AS bare_quantity,
                       coalesce(sum(net - vat) FILTER (WHERE cost = 0 AND net <> 0), 0) AS bare_net
                FROM lines GROUP BY 1, 2, 3, 4)
            SELECT x.branch_id, x.device_id, x.kind, x.product_id, x.sku, coalesce(x.name, p.name, x.sku) AS name, x.net, x.vat, x.cost,
                   x.bare_quantity, x.bare_net, CASE WHEN b.average_cost > 0 THEN b.average_cost END AS average_cost
            FROM sums x
            LEFT JOIN reporting.products p ON p.tenant_id = {tenantId} AND p.id = x.product_id
            LEFT JOIN LATERAL (
                SELECT s.average_cost FROM reporting.stock_balances s
                WHERE s.tenant_id = {tenantId} AND s.branch_id = x.branch_id AND s.product_id = x.product_id AND s.average_cost > 0
                ORDER BY s.area = CASE x.kind WHEN 2 THEN 4 WHEN 1 THEN 2 ELSE 1 END DESC, s.area LIMIT 1) b ON true
            """).ToListAsync(cancellationToken);
    }

    // The service of a sale line, as SoldBy and PortalBusinesses.One: food by the order on the sale, the Sell till's goods by the product.
    public async Task<IReadOnlyList<PortalServiceSales>> ServiceTotalsAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc, PortalSoldBy by,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(by);
        var (from, to) = (fromUtc.ToUniversalTime(), toUtc.ToUniversalTime());
        return await db.Database.SqlQuery<PortalServiceSales>($"""
            SELECT CASE WHEN s.order_code IS NOT NULL THEN 4 WHEN s.order_type IS NOT NULL AND s.order_type <> 'None' THEN 2
                        WHEN s.branch_id = ANY({by.GadgetsOnlyStores}) OR (s.branch_id = ANY({by.SplitStores}) AND l.product_id = ANY({by.GadgetProducts})) THEN 8
                        ELSE 1 END AS service, count(DISTINCT s.id)::int AS sales, sum(l.net) AS amount
            FROM reporting.sales s JOIN reporting.sale_lines l ON l.tenant_id = s.tenant_id AND l.sale_id = s.id
            WHERE s.tenant_id = {tenantId} AND ({storeId}::uuid IS NULL OR s.branch_id = {storeId}) AND s.voided_at IS NULL
              AND s.occurred_at >= {from} AND s.occurred_at < {to}
            GROUP BY 1
            """).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PortalServiceSale>> ServiceSalesAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc, PortalSoldBy by, int max,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(by);
        var (from, to, service) = (fromUtc.ToUniversalTime(), toUtc.ToUniversalTime(), (int)by.Business);
        return await db.Database.SqlQuery<PortalServiceSale>($"""
            WITH parts AS (
                SELECT s.id, CASE WHEN s.order_code IS NOT NULL THEN 4 WHEN s.order_type IS NOT NULL AND s.order_type <> 'None' THEN 2
                                  WHEN s.branch_id = ANY({by.GadgetsOnlyStores}) OR (s.branch_id = ANY({by.SplitStores}) AND l.product_id = ANY({by.GadgetProducts})) THEN 8
                                  ELSE 1 END AS service, l.net
                FROM reporting.sales s LEFT JOIN reporting.sale_lines l ON l.tenant_id = s.tenant_id AND l.sale_id = s.id
                WHERE s.tenant_id = {tenantId} AND ({storeId}::uuid IS NULL OR s.branch_id = {storeId}) AND s.occurred_at >= {from} AND s.occurred_at < {to}),
            whole AS (
                SELECT id, bit_or(service) AS services, sum(net) FILTER (WHERE service = {service}) AS net, count(*) FILTER (WHERE service = {service}) AS lines
                FROM parts GROUP BY id HAVING {service} = 0 OR (bit_or(service) & {service}) <> 0)
            SELECT s.id, s.number, s.series_number, s.occurred_at, b.name AS store_name, coalesce(d.device_name, '?') AS device_name,
                   CASE WHEN {service} = 0 OR w.services = {service} THEN s.total ELSE w.net END AS amount,
                   CASE WHEN {service} = 0 OR w.services = {service} THEN s.discounts ELSE 0 END AS discounts,
                   CASE WHEN {service} = 0 OR w.services = {service} THEN s.line_count ELSE w.lines END::int AS lines,
                   w.services, s.order_type, s.order_code, s.voided_at, s.void_number
            FROM whole w JOIN reporting.sales s ON s.tenant_id = {tenantId} AND s.id = w.id
            JOIN organization.branches b ON b.id = s.branch_id
            LEFT JOIN identity.devices d ON d.id = s.device_id
            ORDER BY s.occurred_at DESC, s.id DESC LIMIT {Math.Clamp(max, 1, 1000)}
            """).ToListAsync(cancellationToken);
    }

    /// <summary>The sales a business can have lines on: food by the order on the sale, goods by what the store sells.</summary>
    private static IQueryable<CloudSaleRecord> SoldBy(PortalSoldBy by, IQueryable<CloudSaleRecord> sales)
    {
        var gadgetsOnly = by.GadgetsOnlyStores;
        var split = by.SplitStores;
        return by.Business switch
        {
            BusinessArea.Carinderia => sales.Where(s => s.OrderType != null && s.OrderType != "None" && s.OrderCode == null),
            BusinessArea.FastFood => sales.Where(s => s.OrderCode != null),
            BusinessArea.Gadgets => sales.Where(s => (s.OrderType == null || s.OrderType == "None")
                                                     && (gadgetsOnly.Contains(s.BranchId) || split.Contains(s.BranchId))),
            _ => sales.Where(s => (s.OrderType == null || s.OrderType == "None") && !gadgetsOnly.Contains(s.BranchId)),
        };
    }

    public async Task<IReadOnlyList<PortalFoodTotal>> FoodAsync(Guid tenantId, Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc, bool fast,
        CancellationToken cancellationToken = default)
    {
        var sales = db.Sales.AsNoTracking().Where(s => s.TenantId == tenantId && (storeId == null || s.BranchId == storeId)
                                                        && s.OccurredAt >= fromUtc && s.OccurredAt < toUtc && s.VoidedAt == null
                                                        && s.OrderType != null && s.OrderType != "None" && (s.OrderCode != null) == fast);
        var types = await sales.GroupBy(s => s.OrderType!)
            .Select(g => new PortalFoodTotal("Order type", g.Key, g.Count(), g.Sum(s => s.Total), g.Sum(s => s.ChannelCommission),
                g.Sum(s => s.GuestCount ?? 0)))
            .ToListAsync(cancellationToken);
        var channels = await sales.Where(s => s.ChannelName != null).GroupBy(s => s.ChannelName!)
            .Select(g => new PortalFoodTotal("Channel", g.Key, g.Count(), g.Sum(s => s.Total), g.Sum(s => s.ChannelCommission),
                g.Sum(s => s.GuestCount ?? 0)))
            .ToListAsync(cancellationToken);
        return types.OrderByDescending(t => t.Total).Concat(channels.OrderByDescending(c => c.Total)).ToList();
    }

    public async Task<(IReadOnlyList<PortalSaleFacts> Sales, IReadOnlyList<PortalReturnFacts> Returns)> MonthFactsAsync(Guid tenantId,
        Guid? storeId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default)
    {
        var sales = await db.Sales.AsNoTracking()
            .Where(s => s.TenantId == tenantId && (storeId == null || s.BranchId == storeId) && s.OccurredAt >= fromUtc && s.OccurredAt < toUtc)
            .Select(s => new PortalSaleFacts(s.BranchId, s.OccurredAt, s.Gross, s.Discounts, s.SpecialDiscounts, s.VatExemptions, s.VatableSales,
                s.Vat, s.VatExemptSales, s.ZeroRatedSales, s.Total, s.VoidedAt != null))
            .ToListAsync(cancellationToken);
        var returns = await db.SaleReturns.AsNoTracking()
            .Where(r => r.TenantId == tenantId && (storeId == null || r.BranchId == storeId) && r.OccurredAt >= fromUtc && r.OccurredAt < toUtc)
            .Select(r => new PortalReturnFacts(r.BranchId, r.OccurredAt, r.Total))
            .ToListAsync(cancellationToken);
        return (sales, returns);
    }
}

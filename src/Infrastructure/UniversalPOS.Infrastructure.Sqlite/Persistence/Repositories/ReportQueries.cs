using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Reports;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Converters;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

/// <summary>
/// Read-only report SQL over the store's local records. Money and quantities are scaled longs (×10,000), timestamps fixed-width
/// UTC text, GUIDs upper-case text, enums their names. Every query filters on indexed columns (branch + occurred_at).
/// </summary>
internal sealed class ReportQueries(LocalDbContext db) : IReportQueries
{
    private const decimal Scale = 10_000m;

    public async Task<SalesAggregate> SalesAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default)
    {
        SalesAggregate? result = null;
        await RunAsync(async connection =>
        {
            var p = Period(branchId, fromUtc, toUtc);
            long[] s;
            await using (var cmd = Command(connection, p,
                             "SELECT COUNT(*), COALESCE(SUM(gross_total),0), COALESCE(SUM(line_discounts + sale_discount),0), COALESCE(SUM(special_discounts),0), " +
                             "COALESCE(SUM(vat_exemptions),0), COALESCE(SUM(total),0), COALESCE(SUM(vat_amount),0), COALESCE(SUM(vatable_sales),0), " +
                             "COALESCE(SUM(vat_exempt_sales),0), COALESCE(SUM(zero_rated_sales),0), COALESCE(SUM(cost_total),0) " +
                             "FROM sales WHERE branch_id = $branch AND status = 'Completed' AND occurred_at >= $from AND occurred_at < $to"))
            {
                s = await LongsAsync(cmd, 11, cancellationToken);
            }

            long[] r;
            await using (var cmd = Command(connection, p,
                             "SELECT COUNT(*), COALESCE(SUM(total),0), COALESCE(SUM(vat_amount),0), " +
                             "COALESCE((SELECT SUM(l.cost_amount) FROM sale_return_lines l JOIN sale_returns x ON x.id = l.sale_return_id " +
                             "WHERE x.branch_id = $branch AND x.occurred_at >= $from AND x.occurred_at < $to),0) " +
                             "FROM sale_returns WHERE branch_id = $branch AND occurred_at >= $from AND occurred_at < $to"))
            {
                r = await LongsAsync(cmd, 4, cancellationToken);
            }

            long[] v;
            await using (var cmd = Command(connection, p,
                             "SELECT COUNT(*), COALESCE(SUM(s.total),0) FROM sale_voids v JOIN sales s ON s.id = v.sale_id " +
                             "WHERE v.branch_id = $branch AND v.occurred_at >= $from AND v.occurred_at < $to"))
            {
                v = await LongsAsync(cmd, 2, cancellationToken);
            }

            result = new SalesAggregate((int)s[0], M(s[1]), M(s[2]), M(s[3]), M(s[4]), M(s[5]), M(s[6]), M(s[7]), M(s[8]), M(s[9]), M(s[10]),
                (int)r[0], M(r[1]), M(r[2]), M(r[3]), (int)v[0], M(v[1]));
        }, cancellationToken);
        return result!;
    }

    public async Task<IReadOnlyList<HourAggregate>> SalesByHourAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        var rows = new List<HourAggregate>();
        await RunAsync(async connection =>
        {
            await using var cmd = Command(connection, Period(branchId, fromUtc, toUtc),
                "SELECT substr(s.occurred_at, 1, 13) AS h, COUNT(*), SUM(s.total), SUM(s.vat_amount), " +
                "SUM(s.cost_total), SUM(s.vatable_sales), SUM(s.vat_exempt_sales), " +
                "SUM(s.zero_rated_sales), SUM(s.line_discounts + s.sale_discount), SUM(s.special_discounts), SUM(s.gross_total) " +
                "FROM sales s WHERE s.branch_id = $branch AND s.status = 'Completed' AND s.occurred_at >= $from AND s.occurred_at < $to GROUP BY h ORDER BY h");
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                var hour = DateTimeOffset.ParseExact(r.GetString(0) + ":00:00Z", "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                rows.Add(new HourAggregate(hour, r.GetInt32(1), M(r.GetInt64(2)), M(r.GetInt64(3)), M(r.GetInt64(4)), M(r.GetInt64(5)), M(r.GetInt64(6)),
                    M(r.GetInt64(7)), M(r.GetInt64(8)), M(r.GetInt64(9)), M(r.GetInt64(10))));
            }
        }, cancellationToken);
        return rows;
    }

    public Task<IReadOnlyList<GroupAggregate>> SalesByProductAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default, AreaFilter? area = null) =>
        GroupAsync(branchId, fromUtc, toUtc,
            "SELECT l.product_id AS k, MAX(l.name) AS n, MAX(l.sku) AS d, SUM(l.quantity_in_base) AS q, SUM(l.net) AS a, SUM(l.vat_amount) AS v, " +
            "SUM(l.cost_amount) AS c, COUNT(DISTINCT s.id) AS cnt FROM sale_lines l JOIN sales s ON s.id = l.sale_id " +
            "WHERE s.branch_id = $branch AND s.status = 'Completed' AND s.occurred_at >= $from AND s.occurred_at < $to" + SoldBy(area, "s") + " GROUP BY l.product_id",
            "SELECT l.product_id AS k, MAX(l.name) AS n, MAX(l.sku) AS d, SUM(l.quantity_in_base) AS q, SUM(l.amount) AS a, SUM(l.vat) AS v, " +
            "SUM(l.cost_amount) AS c, 0 AS cnt FROM sale_return_lines l JOIN sale_returns x ON x.id = l.sale_return_id " +
            "WHERE x.branch_id = $branch AND x.occurred_at >= $from AND x.occurred_at < $to" + ReturnedTo(area) + " GROUP BY l.product_id",
            cancellationToken);

    public Task<IReadOnlyList<GroupAggregate>> SalesByCategoryAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default, AreaFilter? area = null) =>
        GroupAsync(branchId, fromUtc, toUtc,
            "SELECT COALESCE(p.category_id, '') AS k, COALESCE(MAX(c.name), 'No category') AS n, NULL AS d, 0 AS q, SUM(l.net) AS a, " +
            "SUM(l.vat_amount) AS v, SUM(l.cost_amount) AS c, COUNT(DISTINCT s.id) AS cnt FROM sale_lines l JOIN sales s ON s.id = l.sale_id " +
            "LEFT JOIN products p ON p.id = l.product_id LEFT JOIN categories c ON c.id = p.category_id " +
            "WHERE s.branch_id = $branch AND s.status = 'Completed' AND s.occurred_at >= $from AND s.occurred_at < $to" + SoldBy(area, "s") + " GROUP BY k",
            "SELECT COALESCE(p.category_id, '') AS k, COALESCE(MAX(c.name), 'No category') AS n, NULL AS d, 0 AS q, SUM(l.amount) AS a, " +
            "SUM(l.vat) AS v, SUM(l.cost_amount) AS c, 0 AS cnt FROM sale_return_lines l JOIN sale_returns x ON x.id = l.sale_return_id " +
            "LEFT JOIN products p ON p.id = l.product_id LEFT JOIN categories c ON c.id = p.category_id " +
            "WHERE x.branch_id = $branch AND x.occurred_at >= $from AND x.occurred_at < $to" + ReturnedTo(area) + " GROUP BY k",
            cancellationToken);

    public Task<IReadOnlyList<GroupAggregate>> SalesByCashierAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default) =>
        GroupAsync(branchId, fromUtc, toUtc,
            "SELECT s.user_id AS k, COALESCE(MAX(u.display_name), 'Unknown') AS n, NULL AS d, 0 AS q, SUM(s.total) AS a, SUM(s.vat_amount) AS v, " +
            "SUM(s.cost_total) AS c, COUNT(*) AS cnt FROM sales s " +
            "LEFT JOIN users u ON u.id = s.user_id " +
            "WHERE s.branch_id = $branch AND s.status = 'Completed' AND s.occurred_at >= $from AND s.occurred_at < $to GROUP BY s.user_id",
            "SELECT x.user_id AS k, COALESCE(MAX(u.display_name), 'Unknown') AS n, NULL AS d, 0 AS q, SUM(x.total) AS a, SUM(x.vat_amount) AS v, " +
            "SUM((SELECT COALESCE(SUM(l.cost_amount),0) FROM sale_return_lines l WHERE l.sale_return_id = x.id)) AS c, 0 AS cnt FROM sale_returns x " +
            "LEFT JOIN users u ON u.id = x.user_id WHERE x.branch_id = $branch AND x.occurred_at >= $from AND x.occurred_at < $to GROUP BY x.user_id",
            cancellationToken);

    public Task<IReadOnlyList<GroupAggregate>> SalesBySalespersonAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default) =>
        GroupAsync(branchId, fromUtc, toUtc,
            "SELECT l.salesperson_id AS k, MAX(l.salesperson_name) AS n, NULL AS d, SUM(l.quantity_in_base) AS q, SUM(l.net) AS a, SUM(l.vat_amount) AS v, " +
            "SUM(l.cost_amount) AS c, COUNT(DISTINCT s.id) AS cnt FROM sale_lines l JOIN sales s ON s.id = l.sale_id " +
            "WHERE s.branch_id = $branch AND s.status = 'Completed' AND s.occurred_at >= $from AND s.occurred_at < $to " +
            "AND l.salesperson_id IS NOT NULL GROUP BY l.salesperson_id",
            "SELECT o.salesperson_id AS k, MAX(o.salesperson_name) AS n, NULL AS d, SUM(l.quantity_in_base) AS q, SUM(l.amount) AS a, SUM(l.vat) AS v, " +
            "SUM(l.cost_amount) AS c, 0 AS cnt FROM sale_return_lines l JOIN sale_returns x ON x.id = l.sale_return_id " +
            "JOIN sale_lines o ON o.sale_id = x.sale_id AND o.line_number = l.sale_line_number " +
            "WHERE x.branch_id = $branch AND x.occurred_at >= $from AND x.occurred_at < $to AND o.salesperson_id IS NOT NULL GROUP BY o.salesperson_id",
            cancellationToken);

    public async Task<IReadOnlyList<MethodAggregate>> SalesByMethodAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        var rows = new List<MethodAggregate>();
        await RunAsync(async connection =>
        {
            await using var cmd = Command(connection, Period(branchId, fromUtc, toUtc),
                "SELECT p.method_code, MAX(p.method_name), COUNT(*), SUM(p.amount) FROM sale_payments p JOIN sales s ON s.id = p.sale_id " +
                "WHERE s.branch_id = $branch AND s.status = 'Completed' AND s.occurred_at >= $from AND s.occurred_at < $to " +
                "GROUP BY p.method_code ORDER BY SUM(p.amount) DESC");
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                rows.Add(new MethodAggregate(r.GetString(0), r.GetString(1), r.GetInt32(2), M(r.GetInt64(3))));
            }
        }, cancellationToken);
        return rows;
    }

    public async Task<IReadOnlyList<StockAggregate>> StockAsync(Guid tenantId, Guid branchId, bool withLastSold,
        CancellationToken cancellationToken = default, AreaFilter? area = null)
    {
        var rows = new List<StockAggregate>();
        await RunAsync(async connection =>
        {
            // The last sale of each product reads every sale line of the store, so only the reports that show it ask for it.
            var last = withLastSold
                ? "SELECT l.product_id, MAX(s.occurred_at) AS at FROM sale_lines l JOIN sales s ON s.id = l.sale_id " +
                  "WHERE s.branch_id = $branch AND s.status = 'Completed' GROUP BY l.product_id"
                : "SELECT NULL AS product_id, NULL AS at WHERE 0";
            await using var cmd = Command(connection, [new("$tenant", Key(tenantId)), new("$branch", Key(branchId))],
                $"WITH last AS ({last}) " +
                "SELECT p.id, p.sku, p.name, c.name, u.code, COALESCE(b.on_hand,0), COALESCE(b.average_cost,0), COALESCE(b.value,0), " +
                "COALESCE(b.reorder_level,0), last.at FROM products p JOIN units u ON u.id = p.base_unit_id " +
                "LEFT JOIN categories c ON c.id = p.category_id " + StockRepository.BalanceJoin(area) + " " +
                "LEFT JOIN last ON last.product_id = p.id WHERE p.tenant_id = $tenant AND p.is_active = 1 AND p.type = 'Stock' AND " + StockRepository.HereSql +
                (area is null ? string.Empty : $" AND {StockRepository.AreaSql(area)}"));
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                rows.Add(new StockAggregate(Guid.Parse(r.GetString(0)), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
                    r.GetString(4), M(r.GetInt64(5)), M(r.GetInt64(6)), M(r.GetInt64(7)), M(r.GetInt64(8)), r.IsDBNull(9) ? null : Time(r.GetString(9))));
            }
        }, cancellationToken);
        return rows;
    }

    public async Task<IReadOnlyList<MovementAggregate>> MovementsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default, AreaFilter? area = null)
    {
        var rows = new List<MovementAggregate>();
        await RunAsync(async connection =>
        {
            await using var cmd = Command(connection, Period(branchId, fromUtc, toUtc),
                "SELECT m.product_id, MAX(p.sku), MAX(p.name), m.type, m.reason, SUM(m.quantity_delta), SUM(m.cost_amount), COUNT(*) " +
                "FROM stock_movements m JOIN products p ON p.id = m.product_id " +
                "WHERE m.branch_id = $branch AND m.occurred_at >= $from AND m.occurred_at < $to" +
                (area is null ? string.Empty : $" AND m.area = {StockRepository.PlaceSql(area)} AND {StockRepository.AreaSql(area)}") + " GROUP BY m.product_id, m.type, m.reason");
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                rows.Add(new MovementAggregate(Guid.Parse(r.GetString(0)), r.GetString(1), r.GetString(2), r.GetString(3),
                    r.IsDBNull(4) ? null : r.GetString(4), M(r.GetInt64(5)), M(r.GetInt64(6)), r.GetInt32(7)));
            }
        }, cancellationToken);
        return rows;
    }

    public async Task<InventoryFacts> InventoryAsync(Guid tenantId, Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default, AreaFilter? area = null)
    {
        var items = new List<InventoryItem>();
        var balances = new List<InventoryBalance>();
        var flows = new List<InventoryFlow>();
        var counted = new HashSet<Guid>();
        await RunAsync(async connection =>
        {
            async Task ReadAsync(string sql, Action<DbDataReader> row)
            {
                await using var cmd = Command(connection, [.. Period(branchId, fromUtc, toUtc), new("$tenant", Key(tenantId))], sql);
                await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await r.ReadAsync(cancellationToken))
                {
                    row(r);
                }
            }

            static StockPlace Place(DbDataReader r, Guid branch) => new(branch, Guid.Parse(r.GetString(0)), (BusinessArea)r.GetInt32(1));

            // With one service only its own stock counts (ServiceRules.Place), as on its Stock screen.
            var own = area is null ? string.Empty : $" AND {StockRepository.AreaSql(area)}";
            string At(string alias) => area is null ? string.Empty : $" AND {alias}.area = {StockRepository.PlaceSql(area)}{own}";
            await ReadAsync("SELECT p.id, p.sku, p.name, c.name, u.code, p.is_active = 1 AND (p.sold_at IS NULL OR instr(p.sold_at, $branch) > 0), u.name " +
                "FROM products p JOIN units u ON u.id = p.base_unit_id LEFT JOIN categories c ON c.id = p.category_id " +
                $"WHERE p.tenant_id = $tenant AND p.type = 'Stock'{own}",
                r => items.Add(new InventoryItem(Guid.Parse(r.GetString(0)), r.GetString(1), r.GetString(2), Text(r, 3), new UnitWords(Guid.Empty, r.GetString(4), r.GetString(6)).Label,
                    r.GetInt32(5) != 0)));
            await ReadAsync("SELECT b.product_id, b.area, b.on_hand, b.average_cost FROM stock_balances b JOIN products p ON p.id = b.product_id " +
                $"WHERE b.branch_id = $branch{At("b")}",
                r => balances.Add(new InventoryBalance(Place(r, branchId), M(r.GetInt64(2)), M(r.GetInt64(3)))));
            await ReadAsync("SELECT m.product_id, m.area, m.type, m.occurred_at >= $to AS later, SUM(m.quantity_delta), " +
                "SUM(CASE WHEN m.reversal_of_id IS NULL THEN 1 ELSE -1 END) FROM stock_movements m JOIN products p ON p.id = m.product_id " +
                $"WHERE m.branch_id = $branch AND m.occurred_at >= $from{At("m")} GROUP BY m.product_id, m.area, m.type, later",
                r => flows.Add(new InventoryFlow(Place(r, branchId), r.GetString(2), r.GetInt32(3) != 0, M(r.GetInt64(4)), r.GetInt32(5))));

            // A count that was the same as the stock leaves no stock change, so it is read from this device's count sheets.
            await ReadAsync("SELECT DISTINCT l.product_id FROM stock_documents d JOIN stock_document_lines l ON l.document_id = d.id JOIN products p ON p.id = l.product_id " +
                "WHERE d.branch_id = $branch AND d.type = 'Count' AND d.status = 'Posted' AND d.reversal_of_id IS NULL AND l.counted IS NOT NULL " +
                "AND d.posted_at >= $from AND d.posted_at < $to" +
                (area is null ? string.Empty : $" AND (d.area IS NULL OR d.area = {(int)area.Show}){own}"),
                r => counted.Add(Guid.Parse(r.GetString(0))));
        }, cancellationToken);
        return new InventoryFacts(items, balances, flows, counted);
    }

    public async Task<IReadOnlyList<InventoryCostStep>> InventoryCostsAsync(Guid branchId, IReadOnlyCollection<Guid> products, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(products);
        var rows = new List<InventoryCostStep>();
        await RunAsync(async connection =>
        {
            foreach (var part in products.Chunk(500))
            {
                var names = part.Select((id, i) => new SqliteParameter($"$p{i}", Key(id))).ToList();
                await using var cmd = Command(connection, [new("$branch", Key(branchId)), new("$to", Stamp(toUtc)), .. names],
                    "SELECT m.product_id, m.area, m.type, m.quantity_delta, m.unit_cost, m.reversal_of_id IS NOT NULL FROM stock_movements m " +
                    $"WHERE m.branch_id = $branch AND m.product_id IN ({string.Join(", ", names.Select(n => n.ParameterName))}) AND m.occurred_at < $to " +
                    "ORDER BY m.occurred_at, m.rowid");
                await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await r.ReadAsync(cancellationToken))
                {
                    rows.Add(new InventoryCostStep(new StockPlace(branchId, Guid.Parse(r.GetString(0)), (BusinessArea)r.GetInt32(1)), r.GetString(2), M(r.GetInt64(3)),
                        M(r.GetInt64(4)), r.GetInt32(5) != 0));
                }
            }
        }, cancellationToken);
        return rows;
    }

    public async Task<IReadOnlyList<SizeAggregate>> FastSizesAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        var rows = new List<SizeAggregate>();
        await RunAsync(async connection =>
        {
            await using var cmd = Command(connection, Period(branchId, fromUtc, toUtc),
                "SELECT l.product_id, l.unit_id, MAX(l.name), SUM(l.quantity), SUM(l.net), COUNT(DISTINCT s.id) FROM sale_lines l JOIN sales s ON s.id = l.sale_id " +
                "WHERE s.branch_id = $branch AND s.status = 'Completed' AND s.occurred_at >= $from AND s.occurred_at < $to AND s.order_code IS NOT NULL " +
                "GROUP BY l.product_id, l.unit_id");
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                rows.Add(new SizeAggregate(Guid.Parse(r.GetString(0)), Guid.Parse(r.GetString(1)), r.GetString(2), M(r.GetInt64(3)), M(r.GetInt64(4)), r.GetInt32(5)));
            }
        }, cancellationToken);
        return rows;
    }

    public async Task<IReadOnlyList<MealAggregate>> FastMealsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        var rows = new List<MealAggregate>();
        await RunAsync(async connection =>
        {
            await using var cmd = Command(connection, Period(branchId, fromUtc, toUtc),
                "SELECT l.meal_name, MAX(l.name), SUM(l.quantity), SUM(l.net + (SELECT COALESCE(SUM(c.net), 0) FROM sale_lines c " +
                "WHERE c.sale_id = l.sale_id AND c.parent_line_number = l.line_number)), COUNT(DISTINCT s.id) FROM sale_lines l JOIN sales s ON s.id = l.sale_id " +
                "WHERE s.branch_id = $branch AND s.status = 'Completed' AND s.occurred_at >= $from AND s.occurred_at < $to AND l.meal_name IS NOT NULL " +
                "GROUP BY l.meal_name, l.product_id, l.unit_id");
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                rows.Add(new MealAggregate(r.GetString(0), r.GetString(1), M(r.GetInt64(2)), M(r.GetInt64(3)), r.GetInt32(4)));
            }
        }, cancellationToken);
        return rows;
    }

    public async Task<IReadOnlyList<PurchaseAggregate>> PurchasesAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, bool byProduct,
        CancellationToken cancellationToken = default, AreaFilter? area = null)
    {
        var rows = new List<PurchaseAggregate>();
        await RunAsync(async connection =>
        {
            // Posted deliveries that were not reversed (a reversed delivery and its reversal both drop out).
            var group = byProduct ? "supplier, l.product_id" : "supplier";
            await using var cmd = Command(connection, Period(branchId, fromUtc, toUtc),
                "SELECT COALESCE(NULLIF(d.supplier, ''), '(no supplier)') AS supplier, " + (byProduct ? "l.product_id, MAX(p.name), " : "NULL, NULL, ") +
                "SUM(l.quantity_in_base), SUM(ROUND((l.quantity / 10000.0) * (COALESCE(l.unit_cost, 0) / 10000.0), 2) * 10000), COUNT(DISTINCT d.id) " +
                "FROM stock_documents d JOIN stock_document_lines l ON l.document_id = d.id LEFT JOIN products p ON p.id = l.product_id " +
                "WHERE d.branch_id = $branch AND d.type = 'Delivery' AND d.status = 'Posted' AND d.reversal_of_id IS NULL " +
                "AND d.posted_at >= $from AND d.posted_at < $to" + (area is null ? string.Empty : $" AND {StockRepository.AreaSql(area)}") +
                $" GROUP BY {group}");
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                rows.Add(new PurchaseAggregate(r.GetString(0), r.IsDBNull(1) ? null : Guid.Parse(r.GetString(1)), r.IsDBNull(2) ? null : r.GetString(2),
                    M(r.GetInt64(3)), decimal.Round(Convert.ToDecimal(r.GetDouble(4), CultureInfo.InvariantCulture) / Scale, 2), r.GetInt32(5)));
            }
        }, cancellationToken);
        return rows;
    }

    public async Task<IReadOnlyList<VoidRow>> VoidsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        var rows = new List<VoidRow>();
        await RunAsync(async connection =>
        {
            await using var cmd = Command(connection, Period(branchId, fromUtc, toUtc),
                "SELECT v.occurred_at, v.number, v.series_number, v.sale_number, s.invoice_number, s.total, v.reason, COALESCE(u.display_name, '') " +
                "FROM sale_voids v JOIN sales s ON s.id = v.sale_id LEFT JOIN users u ON u.id = v.user_id " +
                "WHERE v.branch_id = $branch AND v.occurred_at >= $from AND v.occurred_at < $to ORDER BY v.occurred_at");
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                rows.Add(new VoidRow(Time(r.GetString(0)), r.GetString(1), Text(r, 2), r.GetString(3), Text(r, 4), M(r.GetInt64(5)), r.GetString(6),
                    r.GetString(7)));
            }
        }, cancellationToken);
        return rows;
    }

    public async Task<IReadOnlyList<ReturnRow>> ReturnsAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        var rows = new List<ReturnRow>();
        await RunAsync(async connection =>
        {
            await using var cmd = Command(connection, Period(branchId, fromUtc, toUtc),
                "SELECT x.occurred_at, x.number, x.series_number, x.sale_number, x.original_invoice_number, x.total, x.vat_amount, x.refund_method_name, " +
                "x.reason, COALESCE(u.display_name, '') FROM sale_returns x LEFT JOIN users u ON u.id = x.user_id " +
                "WHERE x.branch_id = $branch AND x.occurred_at >= $from AND x.occurred_at < $to ORDER BY x.occurred_at");
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                rows.Add(new ReturnRow(Time(r.GetString(0)), r.GetString(1), Text(r, 2), r.GetString(3), Text(r, 4), M(r.GetInt64(5)), M(r.GetInt64(6)),
                    r.GetString(7), r.GetString(8), r.GetString(9)));
            }
        }, cancellationToken);
        return rows;
    }

    public async Task<IReadOnlyList<JournalDocRow>> JournalDocumentsAsync(Guid deviceId, string documentType, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        var rows = new List<JournalDocRow>();
        await RunAsync(async connection =>
        {
            await using var cmd = Command(connection,
                [new("$device", Key(deviceId)), new("$type", documentType), new("$from", Stamp(fromUtc)), new("$to", Stamp(toUtc))],
                "SELECT e.occurred_at, e.document_type, e.document_number, u.display_name FROM ejournal_entries e LEFT JOIN users u ON u.id = e.user_id " +
                "WHERE e.device_id = $device AND e.document_type = $type AND e.occurred_at >= $from AND e.occurred_at < $to ORDER BY e.sequence");
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                rows.Add(new JournalDocRow(Time(r.GetString(0)), r.GetString(1), r.GetString(2), Text(r, 3)));
            }
        }, cancellationToken);
        return rows;
    }

    /// <summary>Sale groups minus return groups with the same key (k, n, d, q, a, v, c, cnt columns).</summary>
    private async Task<IReadOnlyList<GroupAggregate>> GroupAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc, string salesSql,
        string returnsSql, CancellationToken ct)
    {
        var rows = new List<GroupAggregate>();
        await RunAsync(async connection =>
        {
            await using var cmd = Command(connection, Period(branchId, fromUtc, toUtc),
                $"SELECT k, MAX(n), MAX(d), SUM(q), SUM(a), SUM(v), SUM(c), SUM(cnt) FROM (SELECT k, n, d, q, a, v, c, cnt FROM ({salesSql}) " +
                $"UNION ALL SELECT k, n, d, -q, -a, -v, -c, cnt FROM ({returnsSql})) GROUP BY k");
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                rows.Add(new GroupAggregate(r.GetString(0), r.IsDBNull(1) ? string.Empty : r.GetString(1), Text(r, 2), M(r.GetInt64(3)), M(r.GetInt64(4)),
                    M(r.GetInt64(5)), M(r.GetInt64(6)), r.GetInt32(7)));
            }
        }, ct);
        return rows;
    }

    private async Task RunAsync(Func<DbConnection, Task> work, CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await work(connection);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    public async Task<IReadOnlyList<FoodSaleRow>> FoodSalesAsync(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        var rows = new List<FoodSaleRow>();
        await RunAsync(async connection =>
        {
            await using var cmd = Command(connection, Period(branchId, fromUtc, toUtc),
                "SELECT s.id, s.occurred_at, s.order_type, s.channel_id, s.channel_name, COALESCE(s.server_user_id, s.user_id) AS sv, " +
                "COALESCE(u.display_name, 'Unknown'), s.guest_count, s.total, " +
                "COALESCE((SELECT SUM(l.net) FROM sale_lines l WHERE l.sale_id = s.id AND l.price_source = 'ServiceCharge'),0), s.channel_commission, s.order_code IS NOT NULL " +
                "FROM sales s LEFT JOIN users u ON u.id = COALESCE(s.server_user_id, s.user_id) " +
                "WHERE s.branch_id = $branch AND s.status = 'Completed' AND s.order_type <> 'None' AND s.occurred_at >= $from AND s.occurred_at < $to " +
                "ORDER BY s.occurred_at");
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                rows.Add(new FoodSaleRow(Guid.Parse(r.GetString(0)), Time(r.GetString(1)), r.GetString(2), r.IsDBNull(3) ? null : Guid.Parse(r.GetString(3)),
                    Text(r, 4), Guid.Parse(r.GetString(5)), r.GetString(6), r.GetInt32(7), M(r.GetInt64(8)), M(r.GetInt64(9)), M(r.GetInt64(10)),
                    r.GetInt32(11) != 0));
            }
        }, cancellationToken);
        return rows;
    }

    /// <summary>
    /// The sale lines (alias l) one business sold. Food is told by the order on the sale, so an item two businesses share counts
    /// where it was sold. Store and Computers and gadgets sell on the same till, so there the item decides.
    /// </summary>
    private static string SoldBy(AreaFilter? area, string sale) => area?.Show switch
    {
        null => string.Empty,
        BusinessArea.Carinderia => $" AND {sale}.order_type <> 'None' AND {sale}.order_code IS NULL",
        BusinessArea.FastFood => $" AND {sale}.order_code IS NOT NULL",
        BusinessArea.Store when (area.Active & BusinessArea.Gadgets) != 0 =>
            $" AND {sale}.order_type = 'None' AND l.product_id NOT IN (SELECT id FROM products WHERE (areas & 9) = 8)",
        BusinessArea.Gadgets when (area.Active & BusinessArea.Store) != 0 =>
            $" AND {sale}.order_type = 'None' AND l.product_id IN (SELECT id FROM products WHERE (areas & 9) = 8)",
        _ => $" AND {sale}.order_type = 'None'",
    };

    private static string ReturnedTo(AreaFilter? area) =>
        area is null ? string.Empty : $" AND EXISTS (SELECT 1 FROM sales o WHERE o.id = x.sale_id{SoldBy(area, "o")})";

    private static List<SqliteParameter> Period(Guid branchId, DateTimeOffset fromUtc, DateTimeOffset toUtc) =>
        [new("$branch", Key(branchId)), new("$from", Stamp(fromUtc)), new("$to", Stamp(toUtc))];

    private static DbCommand Command(DbConnection connection, List<SqliteParameter> parameters, string sql)
    {
        var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        foreach (var p in parameters)
        {
            cmd.Parameters.Add(new SqliteParameter(p.ParameterName, p.Value));
        }

        return cmd;
    }

    private static async Task<long[]> LongsAsync(DbCommand cmd, int count, CancellationToken ct)
    {
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        var values = new long[count];
        for (var i = 0; i < count; i++)
        {
            values[i] = r.IsDBNull(i) ? 0 : r.GetInt64(i);
        }

        return values;
    }

    private static decimal M(long scaled) => scaled / Scale;

    private static string? Text(DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static string Key(Guid id) => id.ToString("D").ToUpperInvariant();

    private static string Stamp(DateTimeOffset t) => t.UtcDateTime.ToString(UtcDateTimeOffsetToStringConverter.Format, CultureInfo.InvariantCulture);

    private static DateTimeOffset Time(string text) =>
        new(DateTime.SpecifyKind(DateTime.ParseExact(text, UtcDateTimeOffsetToStringConverter.Format, CultureInfo.InvariantCulture), DateTimeKind.Utc));
}

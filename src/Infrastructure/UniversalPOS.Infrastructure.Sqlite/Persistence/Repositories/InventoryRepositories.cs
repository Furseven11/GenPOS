using System.Data.Common;
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Infrastructure.Sqlite.Persistence.Records;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence.Repositories;

internal sealed class StockRepository(LocalDbContext db) : IStockRepository
{
    public async Task<StockQueryResult> QueryStockAsync(StockQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var parameters = new List<SqliteParameter>
        {
            new("$tenant", Key(query.TenantId)),
            new("$branch", Key(query.BranchId)),
            new("$stock", nameof(ProductType.Stock)),
        };
        var where = new StringBuilder($"p.tenant_id = $tenant AND p.is_active = 1 AND p.type = $stock AND {HereSql}");
        var words = CatalogText.SearchKey(query.Text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < words.Length; i++)
        {
            where.Append(CultureInfo.InvariantCulture, $" AND instr(p.search_key, $w{i}) > 0");
            parameters.Add(new SqliteParameter($"$w{i}", words[i]));
        }

        if (query.CategoryIds is not null)
        {
            var names = query.CategoryIds.Select((id, i) =>
            {
                parameters.Add(new SqliteParameter($"$c{i}", Key(id)));
                return $"$c{i}";
            }).ToList();
            var none = query.CategoryIds.Contains(Guid.Empty) ? " OR p.category_id IS NULL" : string.Empty;
            where.Append(names.Count == 0 ? " AND 0" : $" AND (p.category_id IN ({string.Join(", ", names)}){none})");
        }

        if (query.Area is { } area)
        {
            where.Append(CultureInfo.InvariantCulture, $" AND {AreaSql(area)}");
        }

        const string onHand = "COALESCE(b.on_hand, 0)";
        const string reorder = "COALESCE(b.reorder_level, 0)";
        const string isOut = $"{onHand} <= 0";
        const string isLow = $"({onHand} > 0 AND {reorder} > 0 AND {onHand} <= {reorder})";
        var status = query.Status switch
        {
            StockStatusFilter.Low => isLow,
            StockStatusFilter.Out => isOut,
            StockStatusFilter.LowOrOut => $"({isOut} OR {isLow})",
            _ => "1",
        };
        var from = $"FROM products p {BalanceJoin(query.Area)} WHERE {where}";

        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            // One scan: window totals over everything matching text and category, then the page of rows passing the status filter.
            int matching = 0, low = 0, outCount = 0;
            decimal total = 0m;
            var rows = new List<(Guid Id, string Sku, string Name, Guid BaseUnit, Guid? Category, long OnHand, long Avg, long Value, long Reorder, BusinessArea Areas)>();
            parameters.Add(new SqliteParameter("$take", Math.Max(query.Take, 0)));
            var inner =
                "SELECT p.id, p.sku, p.name, p.base_unit_id, p.category_id, COALESCE(b.on_hand, 0) AS on_hand, " +
                "COALESCE(b.average_cost, 0) AS average_cost, COALESCE(b.value, 0) AS value, COALESCE(b.reorder_level, 0) AS reorder_level, " +
                $"CASE WHEN {status} THEN 1 ELSE 0 END AS m, SUM(CASE WHEN {status} THEN 1 ELSE 0 END) OVER () AS matching, " +
                $"SUM(CASE WHEN {isLow} THEN 1 ELSE 0 END) OVER () AS low, SUM(CASE WHEN {isOut} THEN 1 ELSE 0 END) OVER () AS out_count, " +
                $"SUM(COALESCE(b.value, 0)) OVER () AS total, CASE WHEN {isOut} THEN 0 WHEN {isLow} THEN 1 ELSE 2 END AS level, p.areas {from}";
            await using (var cmd = Command(connection, parameters,
                $"SELECT * FROM ({inner}) ORDER BY m DESC, {(query.LowFirst ? "level, " : string.Empty)}name COLLATE NOCASE LIMIT $take"))
            await using (var r = await cmd.ExecuteReaderAsync(cancellationToken))
            {
                // Matching rows come first; a first row that does not match still carries the totals.
                while (await r.ReadAsync(cancellationToken))
                {
                    matching = r.GetInt32(10);
                    low = r.GetInt32(11);
                    outCount = r.GetInt32(12);
                    total = r.GetInt64(13) / 10_000m;
                    if (r.GetInt32(9) == 0)
                    {
                        break;
                    }

                    rows.Add((Guid.Parse(r.GetString(0)), r.GetString(1), r.GetString(2), Guid.Parse(r.GetString(3)),
                        r.IsDBNull(4) ? null : Guid.Parse(r.GetString(4)), r.GetInt64(5), r.GetInt64(6), r.GetInt64(7), r.GetInt64(8), (BusinessArea)r.GetInt32(15)));
                }
            }

            // Largest pack size of each returned product, for "3 SACK + 12 KG".
            var packs = new Dictionary<Guid, (Guid Unit, long Size)>();
            if (rows.Count > 0)
            {
                var ids = rows.Select((x, i) => new SqliteParameter($"$p{i}", Key(x.Id))).ToList();
                await using var cmd = Command(connection, ids,
                    "SELECT u.product_id, u.unit_id, u.quantity_in_base FROM product_units u JOIN products p ON p.id = u.product_id " +
                    $"WHERE u.unit_id <> p.base_unit_id AND u.product_id IN ({string.Join(", ", ids.Select(x => x.ParameterName))})");
                await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await r.ReadAsync(cancellationToken))
                {
                    var productId = Guid.Parse(r.GetString(0));
                    var size = r.GetInt64(2);
                    if (!packs.TryGetValue(productId, out var current) || size > current.Size)
                    {
                        packs[productId] = (Guid.Parse(r.GetString(1)), size);
                    }
                }
            }

            var result = rows
                .Select(x => new StockQueryRow(
                    packs.TryGetValue(x.Id, out var pack)
                        ? new StockItem(x.Id, x.Sku, x.Name, x.BaseUnit, x.Category, pack.Unit, pack.Size / 10_000m, x.Areas)
                        : new StockItem(x.Id, x.Sku, x.Name, x.BaseUnit, x.Category, null, 0m, x.Areas),
                    x.OnHand / 10_000m, x.Avg / 10_000m, x.Value / 10_000m, x.Reorder / 10_000m))
                .ToList();
            return new StockQueryResult(result, matching, low, outCount, total);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>The products (alias p) a business lists; the flags are numbers, never user text.</summary>
    internal static string AreaSql(AreaFilter area) => string.Create(CultureInfo.InvariantCulture,
        $"((p.areas & {(int)area.Show}) <> 0 OR (p.areas & {(int)area.Active}) = 0)");

    /// <summary>
    /// The stock (alias b) that counts for a product (alias p): of the service looked at (<see cref="ServiceRules.Place"/>), or of all services of the
    /// branch together.
    /// </summary>
    internal static string BalanceJoin(AreaFilter? area)
    {
        if (area is null || !ServiceRules.IsOne(area.Show))
        {
            return "LEFT JOIN (SELECT product_id, SUM(on_hand) AS on_hand, SUM(value) AS value, SUM(reorder_level) AS reorder_level, "
                + "CASE WHEN SUM(on_hand) > 0 THEN CAST(ROUND(SUM(value) * 10000.0 / SUM(on_hand)) AS INTEGER) ELSE MAX(average_cost) END AS average_cost "
                + "FROM stock_balances WHERE branch_id = $branch GROUP BY product_id) b ON b.product_id = p.id";
        }

        return $"LEFT JOIN stock_balances b ON b.product_id = p.id AND b.branch_id = $branch AND b.area = {PlaceSql(area)}";
    }

    /// <summary>What the branch sells, and what it still has of an item it no longer sells; after <see cref="BalanceJoin"/>.</summary>
    internal const string HereSql = "(p.sold_at IS NULL OR instr(p.sold_at, $branch) > 0 OR COALESCE(b.on_hand, 0) <> 0)";

    /// <summary><see cref="ServiceRules.Place"/> in SQL.</summary>
    internal static string PlaceSql(AreaFilter area)
    {
        var (show, active) = ((int)area.Show, (int)(area.Active & BusinessArea.All));
        return string.Create(CultureInfo.InvariantCulture, $"(CASE WHEN (p.areas & {show}) <> 0 THEN {show} WHEN (p.areas & {active}) <> 0 "
            + $"THEN (p.areas & {active}) & -(p.areas & {active}) WHEN (p.areas & 15) <> 0 THEN (p.areas & 15) & -(p.areas & 15) ELSE 1 END)");
    }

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

    /// <summary>EF Core stores GUIDs in SQLite as upper-case text.</summary>
    private static string Key(Guid id) => id.ToString("D").ToUpperInvariant();

    public async Task<IReadOnlyList<StockItem>> ListStockItemsAsync(Guid tenantId, IReadOnlyCollection<Guid>? productIds,
        CancellationToken cancellationToken = default, Guid? branch = null)
    {
        var products = db.Products.AsNoTracking().IgnoreAutoIncludes()
            .Where(p => p.TenantId == tenantId && p.IsActive && p.Type == ProductType.Stock);
        if (branch is { } at)
        {
            var key = Product.BranchKey(at);
            products = products.Where(p => p.SoldAtKey == null || p.SoldAtKey.Contains(key)
                || db.StockBalances.Any(b => b.BranchId == at && b.ProductId == p.Id && b.OnHand != Quantity.Zero));
        }

        var rows = new List<(Guid Id, string Sku, string Name, Guid BaseUnitId, Guid? CategoryId, BusinessArea Areas)>();
        var packs = new List<(Guid ProductId, Guid UnitId, Quantity Size, Guid BaseUnitId)>();
        foreach (var chunk in productIds is null ? [null] : productIds.Distinct().Chunk(500).Select(c => (Guid[]?)c))
        {
            var query = chunk is null ? products : products.Where(p => chunk.Contains(p.Id));
            rows.AddRange((await query.Select(p => new { p.Id, p.Sku, p.Name, p.BaseUnitId, p.CategoryId, p.Areas }).ToListAsync(cancellationToken))
                .Select(p => (p.Id, p.Sku, p.Name, p.BaseUnitId, p.CategoryId, p.Areas)));
            packs.AddRange((await query.SelectMany(p => p.Units, (p, u) => new { p.Id, u.UnitId, u.QuantityInBase, p.BaseUnitId })
                    .ToListAsync(cancellationToken))
                .Select(u => (u.Id, u.UnitId, u.QuantityInBase, u.BaseUnitId)));
        }

        var largest = packs.Where(u => u.UnitId != u.BaseUnitId).GroupBy(u => u.ProductId)
            .ToDictionary(g => g.Key, g => g.MaxBy(u => u.Size.Value));
        return rows
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(p => largest.TryGetValue(p.Id, out var pack)
                ? new StockItem(p.Id, p.Sku, p.Name, p.BaseUnitId, p.CategoryId, pack.UnitId, pack.Size.Value, p.Areas)
                : new StockItem(p.Id, p.Sku, p.Name, p.BaseUnitId, p.CategoryId, null, 0m, p.Areas))
            .ToList();
    }

    public async Task<StockBalance?> GetBalanceAsync(Guid branchId, Guid productId, BusinessArea area, CancellationToken cancellationToken = default) =>
        await FreshAsync(db.StockBalances.Local.FirstOrDefault(b => b.BranchId == branchId && b.ProductId == productId && b.Area == area), cancellationToken)
        ?? await db.StockBalances.FirstOrDefaultAsync(b => b.BranchId == branchId && b.ProductId == productId && b.Area == area, cancellationToken);

    public async Task<IReadOnlyList<StockBalance>> ListBalancesAsync(Guid branchId, IReadOnlyCollection<Guid>? productIds,
        CancellationToken cancellationToken = default)
    {
        var query = db.StockBalances.AsNoTracking().Where(b => b.BranchId == branchId);
        if (productIds is not null)
        {
            // Keep the IN list small enough for SQLite's parameter limit.
            var result = new List<StockBalance>();
            foreach (var chunk in productIds.Distinct().Chunk(500))
            {
                result.AddRange(await query.Where(b => chunk.Contains(b.ProductId)).ToListAsync(cancellationToken));
            }

            return Merge(result, b => b.BranchId == branchId && productIds.Contains(b.ProductId));
        }

        return Merge(await query.ToListAsync(cancellationToken), b => b.BranchId == branchId);
    }

    public async Task<IReadOnlyList<StockMovement>> ListMovementsAsync(Guid branchId, Guid productId, BusinessArea? area, int take,
        CancellationToken cancellationToken = default) =>
        await db.StockMovements.AsNoTracking()
            .Where(m => m.BranchId == branchId && m.ProductId == productId && (area == null || m.Area == area))
            .OrderByDescending(m => m.OccurredAt)
            .Take(take)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<StockMovement>> ListMovementsByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default) =>
        await db.StockMovements.AsNoTracking().Where(m => m.DocumentId == documentId).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<CostLot>> ListCostLotsByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default) =>
        await db.CostLots.Where(l => l.DocumentId == documentId).ToListAsync(cancellationToken);

    public void Add(StockBalance balance) => db.StockBalances.Add(balance);

    public void Add(StockMovement movement) => db.StockMovements.Add(movement);

    public void Add(CostLot lot) => db.CostLots.Add(lot);

    /// <summary>One read earlier and not changed here may be out of date: a download can have changed the stock since.</summary>
    private async Task<StockBalance?> FreshAsync(StockBalance? tracked, CancellationToken cancellationToken)
    {
        if (tracked is not null && db.Entry(tracked) is { State: EntityState.Unchanged } entry)
        {
            await entry.ReloadAsync(cancellationToken);
        }

        return tracked;
    }

    /// <summary>Read-only rows from the database, replaced by the tracked instance where it was changed or staged here.</summary>
    private List<StockBalance> Merge(List<StockBalance> saved, Func<StockBalance, bool> filter)
    {
        var tracked = db.StockBalances.Local.Where(filter).Where(b => db.Entry(b).State is EntityState.Added or EntityState.Modified).ToDictionary(b => b.Id);
        var result = saved.Where(b => !tracked.ContainsKey(b.Id)).ToList();
        result.AddRange(tracked.Values);
        return result;
    }
}

internal sealed class StockDocumentRepository(LocalDbContext db) : IStockDocumentRepository
{
    public async Task<StockDocument?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        db.StockDocuments.Local.FirstOrDefault(d => d.Id == id)
        ?? await db.StockDocuments.FirstOrDefaultAsync(d => d.Id == id, cancellationToken);

    public async Task<IReadOnlyList<StockDocument>> ListAsync(Guid branchId, bool includePosted, int take, AreaFilter? area = null,
        CancellationToken cancellationToken = default)
    {
        var query = db.StockDocuments.AsNoTracking().IgnoreAutoIncludes().Where(d => d.BranchId == branchId);
        if (!includePosted)
        {
            query = query.Where(d => d.Status == StockDocumentStatus.Draft);
        }

        if (area is not null)
        {
            // Its own documents and transfers into it; older ones without a service by their items.
            query = query.Where(d => d.Area != null ? d.Area == area.Show || d.ToArea == area.Show
                : !d.Lines.Any() || d.Lines.Any(l => db.Products.Any(p => p.Id == l.ProductId && ((p.Areas & area.Show) != 0 || (p.Areas & area.Active) == 0))));
        }

        return await query.OrderByDescending(d => d.UpdatedAt).Take(take).ToListAsync(cancellationToken);
    }

    public void Add(StockDocument document) => db.StockDocuments.Add(document);

    public void Remove(StockDocument draft) => db.StockDocuments.Remove(draft);
}

/// <summary>Running numbers per device and document type in <c>document_sequences</c>; saved with the document.</summary>
internal sealed class DocumentNumberer(LocalDbContext db, IIdGenerator ids) : IDocumentNumberer
{
    public async Task<string> NextAsync(Guid branchId, Guid deviceId, string documentType, CancellationToken cancellationToken = default)
    {
        var sequence = db.DocumentSequences.Local.FirstOrDefault(s => Matches(s, branchId, deviceId, documentType))
            ?? await db.DocumentSequences.FirstOrDefaultAsync(
                s => s.BranchId == branchId && s.TerminalId == deviceId && s.DocumentType == documentType, cancellationToken);
        if (sequence is null)
        {
            sequence = new DocumentSequence
            {
                Id = ids.NewId(), BranchId = branchId, TerminalId = deviceId, DocumentType = documentType, Prefix = documentType, NextValue = 1,
            };
            db.DocumentSequences.Add(sequence);
        }

        var value = sequence.NextValue;
        sequence.NextValue = value + 1;
        return string.Create(CultureInfo.InvariantCulture,
            $"{documentType}-{deviceId.ToString("N")[..8].ToUpperInvariant()}-{value:000000}");
    }

    private static bool Matches(DocumentSequence s, Guid branchId, Guid deviceId, string type) =>
        s.BranchId == branchId && s.TerminalId == deviceId && s.DocumentType == type;
}

using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Inventory;

public enum StockFilter
{
    All = 0,
    Low = 1,
    Out = 2,

    /// <summary>Low or out.</summary>
    NeedsReorder = 3,
}

/// <param name="AverageCost">Null unless the user may see costs.</param>
public sealed record StockRow(
    Guid ProductId,
    string Sku,
    string Name,
    string BaseUnitCode,
    decimal OnHand,
    string OnHandText,
    StockStatus Status,
    decimal ReorderLevel,
    decimal? AverageCost,
    decimal? Value);

/// <summary>Stock on hand at this store for one product, for the product screens ("12 PC", "Low", "Out").</summary>
public sealed record OnHandSummary(Guid ProductId, decimal OnHand, string OnHandText, StockStatus Status);

public sealed record StockListResult(IReadOnlyList<StockRow> Rows, int LowCount, int OutCount, decimal? TotalValue, bool Truncated);

/// <param name="DocumentId">Null when there is nothing to open here: another till's document stays on that till.</param>
/// <param name="OtherTill">Made on another till of this store (docs/SPRINT-20.md).</param>
public sealed record StockMovementRow(
    DateTimeOffset OccurredAt,
    StockMovementType Type,
    string? Reason,
    decimal QuantityDelta,
    string Entered,
    decimal? UnitCost,
    string? DocumentNumber,
    Guid? DocumentId,
    string? UserName,
    bool IsReversal,
    bool OtherTill = false);

public sealed record ProductStockDetails(
    Guid ProductId,
    string Sku,
    string Name,
    string BaseUnitCode,
    decimal OnHand,
    string OnHandText,
    StockStatus Status,
    decimal ReorderLevel,
    decimal? AverageCost,
    decimal? Value,
    IReadOnlyList<StockMovementRow> Movements);

public sealed record StockDocumentRow(
    Guid Id,
    StockDocumentType Type,
    StockDocumentStatus Status,
    string? Number,
    string Title,
    string Detail,
    DateTimeOffset Date,
    bool IsReversal);

public sealed record StockDocumentLineDetails(
    Guid ProductId,
    string Sku,
    string Name,
    Guid UnitId,
    string UnitCode,
    string BaseUnitCode,
    decimal Quantity,
    decimal QuantityInBase,
    decimal? UnitCost,
    StockLineDirection Direction,
    decimal? Expected,
    decimal? Counted,
    IReadOnlyList<string>? Serials = null);

public sealed record StockDocumentDetails(
    Guid Id,
    StockDocumentType Type,
    StockDocumentStatus Status,
    string? Number,
    string? Supplier,
    string? Reference,
    AdjustmentReason? Reason,
    string? Notes,
    bool BlindCount,
    bool IsReversal,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PostedAt,
    decimal? TotalCost,
    IReadOnlyList<StockDocumentLineDetails> Lines,
    Guid? SupplierId = null,
    Guid? PurchaseOrderId = null);

public sealed record OpeningCandidate(Guid ProductId, string Sku, string Name, Guid BaseUnitId, string BaseUnitCode);

/// <summary>Stock on hand, history and documents for the inventory screens. Costs only for inventory.costs.view.</summary>
public sealed class InventoryQueries(
    IAuthorizationService authorization,
    IStockRepository stock,
    IStockDocumentRepository documents,
    IProductRepository products,
    IUnitRepository units,
    ICategoryRepository categories,
    IUserRepository users,
    PermissionResolver permissions,
    IStockTransferRepository transfers,
    Catalog.BusinessAreas areas)
{
    public const int MaxRows = 500;

    public async Task<StockListResult> ListStockAsync(string? text, Guid? categoryId = null, StockFilter filter = StockFilter.All,
        CancellationToken cancellationToken = default, BusinessArea? area = null)
    {
        var actor = await authorization.EnsureAsync(Permissions.InventoryView, null, cancellationToken);
        var showCost = await CanSeeCostsAsync(cancellationToken);
        var categoryIds = categoryId is { } c ? await WithDescendantsAsync(actor.TenantId, c, cancellationToken) : null;
        var status = filter switch
        {
            StockFilter.Low => StockStatusFilter.Low,
            StockFilter.Out => StockStatusFilter.Out,
            StockFilter.NeedsReorder => StockStatusFilter.LowOrOut,
            _ => StockStatusFilter.All,
        };
        var result = await stock.QueryStockAsync(new StockQuery(actor.TenantId, actor.BranchId, text, categoryIds, status, MaxRows,
                await areas.FilterAsync(actor.TenantId, area, cancellationToken)),
            cancellationToken);
        var unitCodes = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.Code);
        var rows = result.Rows.Select(r => new StockRow(r.Item.ProductId, r.Item.Sku, r.Item.Name,
                unitCodes.GetValueOrDefault(r.Item.BaseUnitId, "?"), r.OnHand, OnHandText(r.Item, r.OnHand, unitCodes),
                StockBalance.StatusOf(r.OnHand, r.ReorderLevel), r.ReorderLevel, showCost ? r.AverageCost : null, showCost ? r.Value : null))
            .ToList();
        return new StockListResult(rows, result.LowCount, result.OutCount, showCost ? result.TotalValue : null, result.Matching > rows.Count);
    }

    /// <summary>
    /// On-hand at this store for the given products (stock items only; non-stock items and services are left out).
    /// Needs inventory.view; one read for the whole list.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, OnHandSummary>> OnHandAsync(IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        var actor = await authorization.EnsureAsync(Permissions.InventoryView, null, cancellationToken);
        if (productIds.Count == 0)
        {
            return new Dictionary<Guid, OnHandSummary>();
        }

        var items = await stock.ListStockItemsAsync(actor.TenantId, productIds, cancellationToken);
        var balances = (await stock.ListBalancesAsync(actor.BranchId, productIds, cancellationToken)).ToDictionary(b => b.ProductId);
        var unitCodes = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.Code);
        return items.ToDictionary(i => i.ProductId, i =>
        {
            var b = balances.GetValueOrDefault(i.ProductId);
            var onHand = b?.OnHand.Value ?? 0m;
            return new OnHandSummary(i.ProductId, onHand, OnHandText(i, onHand, unitCodes), b?.Status ?? StockStatus.Out);
        });
    }

    public async Task<ProductStockDetails> GetProductStockAsync(Guid productId, int take = 100, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.InventoryView, null, cancellationToken);
        var showCost = await CanSeeCostsAsync(cancellationToken);
        var product = (await stock.ListStockItemsAsync(actor.TenantId, [productId], cancellationToken)).SingleOrDefault()
            ?? throw new ValidationException("This is not an active stock item.");

        var unitCodes = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.Code);
        var balance = await stock.GetBalanceAsync(actor.BranchId, productId, cancellationToken);
        var row = Row(product, balance, unitCodes, showCost);
        var movements = await stock.ListMovementsAsync(actor.BranchId, productId, Math.Clamp(take, 1, 1000), cancellationToken);
        var userNames = (await users.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.DisplayName);
        var docNumbers = new Dictionary<Guid, string?>();
        foreach (var docId in movements.Where(m => m.DocumentId is not null).Select(m => m.DocumentId!.Value).Distinct())
        {
            docNumbers[docId] = (await documents.GetAsync(docId, cancellationToken))?.Number;
        }

        foreach (var (id, number) in await transfers.NumbersAsync(docNumbers.Where(d => d.Value is null).Select(d => d.Key).ToList(), cancellationToken))
        {
            docNumbers[id] = number;
        }

        var history = movements.Select(m => new StockMovementRow(
                m.OccurredAt,
                m.Type,
                m.Reason?.ToString(),
                m.QuantityDelta.Value,
                $"{m.QuantityEntered.Value.ToString("0.###", CultureInfo.CurrentCulture)} {unitCodes.GetValueOrDefault(m.UnitId, "?")}",
                showCost ? m.UnitCost.Amount : null,
                m.DocumentId is { } d ? docNumbers.GetValueOrDefault(d) : null,
                m.DeviceId != actor.DeviceId && (m.DocumentId is not { } other || docNumbers.GetValueOrDefault(other) is null) ? null : m.DocumentId,
                userNames.GetValueOrDefault(m.UserId),
                m.ReversalOfId is not null,
                m.DeviceId != actor.DeviceId))
            .ToList();
        return new ProductStockDetails(row.ProductId, row.Sku, row.Name, row.BaseUnitCode, row.OnHand, row.OnHandText, row.Status,
            row.ReorderLevel, row.AverageCost, row.Value, history);
    }

    /// <param name="area">Only documents with an item of this business (and drafts without items yet); null = all.</param>
    public async Task<IReadOnlyList<StockDocumentRow>> ListDocumentsAsync(bool includePosted = true, int take = 100,
        CancellationToken cancellationToken = default, BusinessArea? area = null)
    {
        var actor = await authorization.EnsureAsync(Permissions.InventoryView, null, cancellationToken);
        var list = await documents.ListAsync(actor.BranchId, includePosted, Math.Clamp(take, 1, 500),
            await areas.FilterAsync(actor.TenantId, area, cancellationToken), cancellationToken);
        return list.Select(d =>
            {
                var title = TypeTitle(d.Type) + (d.ReversalOfId is not null ? " reversal" : string.Empty);
                var state = d.Status switch
                {
                    StockDocumentStatus.Draft => "draft",
                    StockDocumentStatus.Reversed => "reversed",
                    _ => "posted",
                };
                var counted = d.Type == StockDocumentType.Count
                    ? $"{d.Lines.Count(l => l.Counted is not null)}/{d.Lines.Count} counted"
                    : $"{d.Lines.Count} line(s)";
                var detail = string.Join(" · ", new[] { d.Number, state, d.Supplier, d.Reason?.ToString(), counted }.Where(x => !string.IsNullOrEmpty(x)));
                return new StockDocumentRow(d.Id, d.Type, d.Status, d.Number, title, detail, d.PostedAt ?? d.UpdatedAt, d.ReversalOfId is not null);
            })
            .ToList();
    }

    public async Task<StockDocumentDetails> GetDocumentAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.InventoryView, null, cancellationToken);
        var showCost = await CanSeeCostsAsync(cancellationToken);
        var d = await documents.GetAsync(documentId, cancellationToken);
        if (d is null || d.TenantId != actor.TenantId || d.BranchId != actor.BranchId)
        {
            throw new ValidationException("Document not found.");
        }

        var unitCodes = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.Code);
        var productIds = d.Lines.Select(l => l.ProductId).ToHashSet();
        var byId = (await stock.ListStockItemsAsync(actor.TenantId, productIds, cancellationToken))
            .ToDictionary(p => p.ProductId, p => (p.Sku, p.Name, p.BaseUnitId));
        foreach (var missing in productIds.Where(id => !byId.ContainsKey(id)))
        {
            // Deactivated since the line was entered.
            if (await products.GetAsync(missing, cancellationToken) is { } gone)
            {
                byId[missing] = (gone.Sku, gone.Name, gone.BaseUnitId);
            }
        }


        // A blind count hides what the system expects, except from people who may see costs (managers).
        var hideExpected = d.BlindCount && d.IsDraft && !showCost;
        var lines = d.Lines.Select(l =>
            {
                var found = byId.TryGetValue(l.ProductId, out var p);
                return new StockDocumentLineDetails(l.ProductId, found ? p.Sku : "?", found ? p.Name : "(unknown product)", l.UnitId,
                    unitCodes.GetValueOrDefault(l.UnitId, "?"), found ? unitCodes.GetValueOrDefault(p.BaseUnitId, "?") : "?",
                    l.Quantity.Value, l.QuantityInBase.Value, showCost ? l.UnitCost.Amount : null, l.Direction,
                    hideExpected ? null : l.Expected?.Value, l.Counted?.Value, l.Serials);
            })
            .ToList();
        decimal? total = showCost && d.Type is StockDocumentType.Delivery or StockDocumentType.Opening
            ? d.Lines.Sum(l => l.UnitCost.Amount * l.Quantity.Value)
            : null;
        return new StockDocumentDetails(d.Id, d.Type, d.Status, d.Number, d.Supplier, d.Reference, d.Reason, d.Notes, d.BlindCount,
            d.ReversalOfId is not null, d.CreatedAt, d.PostedAt, total, lines, d.SupplierId, d.PurchaseOrderId);
    }

    /// <summary>Active stock items with no stock movements at this store yet (they can get opening stock).</summary>
    public async Task<IReadOnlyList<OpeningCandidate>> ListOpeningCandidatesAsync(CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.InventoryReceive, null, cancellationToken);
        var balances = (await stock.ListBalancesAsync(actor.BranchId, null, cancellationToken)).ToDictionary(b => b.ProductId);
        var unitCodes = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.Code);
        return (await stock.ListStockItemsAsync(actor.TenantId, null, cancellationToken))
            .Where(p => !balances.TryGetValue(p.ProductId, out var b) || b.MovementCount == 0)
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(p => new OpeningCandidate(p.ProductId, p.Sku, p.Name, p.BaseUnitId, unitCodes.GetValueOrDefault(p.BaseUnitId, "?")))
            .ToList();
    }

    /// <summary>Checked quietly (no "permission denied" audit entry): it only decides whether cost columns are shown.</summary>
    public async Task<bool> CanSeeCostsAsync(CancellationToken cancellationToken = default)
    {
        var actor = authorization.RequireSignedIn();
        return (await permissions.ResolveAsync(actor.UserId, actor.BranchId, cancellationToken)).Has(Permissions.InventoryCostsView);
    }

    public static string TypeTitle(StockDocumentType type) => type switch
    {
        StockDocumentType.Opening => "Opening stock",
        StockDocumentType.Delivery => "Delivery",
        StockDocumentType.Adjustment => "Adjustment",
        StockDocumentType.Conversion => "Open sack / repack",
        _ => "Stock count",
    };

    /// <summary>"3 SACK + 12 KG": the quantity in the product's largest pack plus the rest in the base unit.</summary>
    public static string OnHandText(StockItem item, decimal onHand, IReadOnlyDictionary<Guid, string> unitCodes)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(unitCodes);
        var baseCode = unitCodes.GetValueOrDefault(item.BaseUnitId, "?");
        string Fmt(decimal v) => v.ToString("0.###", CultureInfo.CurrentCulture);
        if (item.PackUnitId is not { } packUnit || item.PackSize <= 0 || onHand < item.PackSize)
        {
            return $"{Fmt(onHand)} {baseCode}";
        }

        var packs = decimal.Floor(onHand / item.PackSize);
        var rest = onHand - packs * item.PackSize;
        var packText = $"{Fmt(packs)} {unitCodes.GetValueOrDefault(packUnit, "?")}";
        return rest == 0 ? $"{packText} ({Fmt(onHand)} {baseCode})" : $"{packText} + {Fmt(rest)} {baseCode}";
    }

    private static StockRow Row(StockItem p, StockBalance? b, IReadOnlyDictionary<Guid, string> unitCodes, bool showCost)
    {
        var onHand = b?.OnHand.Value ?? 0m;
        return new StockRow(p.ProductId, p.Sku, p.Name, unitCodes.GetValueOrDefault(p.BaseUnitId, "?"), onHand, OnHandText(p, onHand, unitCodes),
            b?.Status ?? StockStatus.Out, b?.ReorderLevel.Value ?? 0m, showCost ? b?.AverageCost.Amount ?? 0m : null,
            showCost ? b?.Value.Amount ?? 0m : null);
    }

    private async Task<HashSet<Guid>> WithDescendantsAsync(Guid tenantId, Guid categoryId, CancellationToken ct)
    {
        var all = await categories.ListAsync(tenantId, ct);
        var result = new HashSet<Guid> { categoryId };
        bool added;
        do
        {
            added = false;
            foreach (var c in all.Where(c => c.ParentId is { } p && result.Contains(p) && !result.Contains(c.Id)))
            {
                result.Add(c.Id);
                added = true;
            }
        }
        while (added);

        return result;
    }
}

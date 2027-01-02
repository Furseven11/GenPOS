using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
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
/// <param name="OtherServices">"Store 36 PC": what the other services of the branch have (docs/SPRINT-39.md).</param>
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
    decimal? Value,
    string? OtherServices = null);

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
    bool OtherTill = false,
    string? Service = null)
{
    /// <summary>"Moved to Carinderia", for goods moved between services on this counter.</summary>
    public string? MovedText { get; init; }
}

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
    IReadOnlyList<StockMovementRow> Movements,
    string? OtherServices = null,
    BusinessArea? Service = null);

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
    IReadOnlyList<string>? Serials = null,
    DateOnly? ExpiresOn = null);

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
    Guid? PurchaseOrderId = null,
    BusinessArea? Area = null,
    BusinessArea? ToArea = null);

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

    public async Task<StockListResult> ListStockAsync(string? text, IReadOnlyCollection<Guid>? categoryIds = null, StockFilter filter = StockFilter.All,
        CancellationToken cancellationToken = default, BusinessArea? area = null, bool lowFirst = false)
    {
        var actor = await authorization.EnsureAsync(Permissions.InventoryView, null, cancellationToken);
        var showCost = await CanSeeCostsAsync(cancellationToken);
        var wanted = categoryIds is { Count: > 0 } ? await WithDescendantsAsync(actor.TenantId, categoryIds, cancellationToken) : null;
        var status = filter switch
        {
            StockFilter.Low => StockStatusFilter.Low,
            StockFilter.Out => StockStatusFilter.Out,
            StockFilter.NeedsReorder => StockStatusFilter.LowOrOut,
            _ => StockStatusFilter.All,
        };
        var result = await stock.QueryStockAsync(new StockQuery(actor.TenantId, actor.BranchId, text, wanted, status, MaxRows,
                await areas.FilterAsync(actor.TenantId, area, cancellationToken), lowFirst),
            cancellationToken);
        var unitCodes = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.Label);
        var others = await OthersAsync(actor, area, result.Rows.Select(r => r.Item).ToList(), unitCodes, cancellationToken);
        var rows = result.Rows.Select(r => new StockRow(r.Item.ProductId, r.Item.Sku, r.Item.Name,
                unitCodes.GetValueOrDefault(r.Item.BaseUnitId, "?"), r.OnHand, OnHandText(r.Item, r.OnHand, unitCodes),
                StockBalance.StatusOf(r.OnHand, r.ReorderLevel), r.ReorderLevel, showCost ? r.AverageCost : null, showCost ? r.Value : null,
                others.GetValueOrDefault(r.Item.ProductId)))
            .ToList();
        return new StockListResult(rows, result.LowCount, result.OutCount, showCost ? result.TotalValue : null, result.Matching > rows.Count);
    }

    /// <summary>
    /// On-hand at this store for the given products (stock items only; non-stock items and services are left out).
    /// Needs inventory.view; one read for the whole list.
    /// </summary>
    /// <param name="area">The service looked at; null = all services of the branch together.</param>
    public async Task<IReadOnlyDictionary<Guid, OnHandSummary>> OnHandAsync(IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken = default, BusinessArea? area = null)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        var actor = await authorization.EnsureAsync(Permissions.InventoryView, null, cancellationToken);
        if (productIds.Count == 0)
        {
            return new Dictionary<Guid, OnHandSummary>();
        }

        var items = await stock.ListStockItemsAsync(actor.TenantId, productIds, cancellationToken);
        var balances = (await stock.ListBalancesAsync(actor.BranchId, productIds, cancellationToken)).ToLookup(b => b.ProductId);
        var active = await areas.ActiveAsync(actor.TenantId, cancellationToken);
        var unitCodes = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.Label);
        return items.ToDictionary(i => i.ProductId, i =>
        {
            var b = Total(balances[i.ProductId].Where(x => area is null || x.Area == ServiceRules.Place(area, i.Areas, active)));
            return new OnHandSummary(i.ProductId, b.OnHand, OnHandText(i, b.OnHand, unitCodes), StockBalance.StatusOf(b.OnHand, b.ReorderLevel));
        });
    }

    public async Task<ProductStockDetails> GetProductStockAsync(Guid productId, int take = 100, CancellationToken cancellationToken = default,
        BusinessArea? area = null)
    {
        var actor = await authorization.EnsureAsync(Permissions.InventoryView, null, cancellationToken);
        var showCost = await CanSeeCostsAsync(cancellationToken);
        var product = (await stock.ListStockItemsAsync(actor.TenantId, [productId], cancellationToken)).SingleOrDefault()
            ?? throw new ValidationException("This is not an active stock item.");

        var unitCodes = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.Label);
        BusinessArea? place = area is null ? null : ServiceRules.Place(area, product.Areas, await areas.ActiveAsync(actor.TenantId, cancellationToken));
        var balances = await stock.ListBalancesAsync(actor.BranchId, [productId], cancellationToken);
        var row = Row(product, Total(balances.Where(b => place is null || b.Area == place)), unitCodes, showCost);
        var movements = await stock.ListMovementsAsync(actor.BranchId, productId, place, Math.Clamp(take, 1, 1000), cancellationToken);
        var userNames = (await users.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.DisplayName);
        var docNumbers = new Dictionary<Guid, string?>();
        var moves = new Dictionary<Guid, (BusinessArea From, BusinessArea To)>();
        foreach (var docId in movements.Where(m => m.DocumentId is not null).Select(m => m.DocumentId!.Value).Distinct())
        {
            var doc = await documents.GetAsync(docId, cancellationToken);
            docNumbers[docId] = doc?.Number;
            if (doc is { Type: StockDocumentType.ServiceTransfer, Area: { } from, ToArea: { } to })
            {
                moves[docId] = (from, to);
            }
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
                m.DeviceId != actor.DeviceId,
                BusinessAreas.Title(m.Area))
            {
                MovedText = m.DocumentId is { } moved && moves.TryGetValue(moved, out var way)
                    ? m.Type == StockMovementType.TransferOut ? $"Moved to {BusinessAreas.Title(way.To)}" : $"Moved from {BusinessAreas.Title(way.From)}" : null,
            })
            .ToList();
        return new ProductStockDetails(row.ProductId, row.Sku, row.Name, row.BaseUnitCode, row.OnHand, row.OnHandText, row.Status,
            row.ReorderLevel, row.AverageCost, row.Value, history,
            place is null ? null : Elsewhere(product, balances, place.Value, unitCodes), place);
    }

    /// <param name="area">Only documents with an item of this business (and drafts without items yet); null = all.</param>
    public async Task<IReadOnlyList<StockDocumentRow>> ListDocumentsAsync(bool includePosted = true, int take = 100,
        CancellationToken cancellationToken = default, BusinessArea? area = null)
    {
        var actor = await authorization.EnsureAsync(Permissions.InventoryView, null, cancellationToken);
        var list = await documents.ListAsync(actor.BranchId, includePosted, Math.Clamp(take, 1, 500),
            await areas.FilterAsync(actor.TenantId, area, cancellationToken), cancellationToken);
        var several = !ServiceRules.IsOne(await areas.ActiveAsync(actor.TenantId, cancellationToken));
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
                var detail = string.Join(" · ", new[] { d.Number, state, d.ToArea is { } to ? $"{BusinessAreas.Title(d.Area!.Value)} to {BusinessAreas.Title(to)}"
                    : several && d.Area is { } own ? BusinessAreas.Title(own) : null, d.Supplier, d.Reason?.ToString(), counted }.Where(x => !string.IsNullOrEmpty(x)));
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

        var unitCodes = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.Label);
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
                    hideExpected ? null : l.Expected?.Value, l.Counted?.Value, l.Serials, l.ExpiresOn);
            })
            .ToList();
        decimal? total = showCost && d.Type is StockDocumentType.Delivery or StockDocumentType.Opening
            ? d.Lines.Sum(l => l.UnitCost.Amount * l.Quantity.Value)
            : null;
        return new StockDocumentDetails(d.Id, d.Type, d.Status, d.Number, d.Supplier, d.Reference, d.Reason, d.Notes, d.BlindCount,
            d.ReversalOfId is not null, d.CreatedAt, d.PostedAt, total, lines, d.SupplierId, d.PurchaseOrderId, d.Area, d.ToArea);
    }

    /// <summary>Active stock items with no stock movements at this store yet (they can get opening stock).</summary>
    public async Task<IReadOnlyList<OpeningCandidate>> ListOpeningCandidatesAsync(CancellationToken cancellationToken = default, BusinessArea? area = null)
    {
        var actor = await authorization.EnsureAsync(Permissions.InventoryReceive, null, cancellationToken);
        var active = await areas.ActiveAsync(actor.TenantId, cancellationToken);
        var lists = await areas.FilterAsync(actor.TenantId, area, cancellationToken);
        var moved = (await stock.ListBalancesAsync(actor.BranchId, null, cancellationToken)).Where(b => b.MovementCount > 0).Select(b => (b.ProductId, b.Area)).ToHashSet();
        var unitCodes = (await units.ListAsync(actor.TenantId, cancellationToken)).ToDictionary(u => u.Id, u => u.Label);
        return (await stock.ListStockItemsAsync(actor.TenantId, null, cancellationToken, actor.BranchId))
            .Where(p => lists is null || lists.Includes(p.Areas))
            .Where(p => !moved.Contains((p.ProductId, ServiceRules.Place(area, p.Areas, active))))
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
        StockDocumentType.ServiceTransfer => "Transfer to another service",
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

    private static StockRow Row(StockItem p, StockTotal b, IReadOnlyDictionary<Guid, string> unitCodes, bool showCost) =>
        new(p.ProductId, p.Sku, p.Name, unitCodes.GetValueOrDefault(p.BaseUnitId, "?"), b.OnHand, OnHandText(p, b.OnHand, unitCodes),
            StockBalance.StatusOf(b.OnHand, b.ReorderLevel), b.ReorderLevel, showCost ? b.AverageCost : null, showCost ? b.Value : null);

    private readonly record struct StockTotal(decimal OnHand, decimal AverageCost, decimal Value, decimal ReorderLevel);

    /// <summary>One service, or several together at their average cost.</summary>
    private static StockTotal Total(IEnumerable<StockBalance> balances)
    {
        var rows = balances.ToList();
        if (rows.Count <= 1)
        {
            return rows.Count == 0 ? default : new StockTotal(rows[0].OnHand.Value, rows[0].AverageCost.Amount, rows[0].Value.Amount, rows[0].ReorderLevel.Value);
        }

        var (onHand, value) = (rows.Sum(b => b.OnHand.Value), rows.Sum(b => b.Value.Amount));
        return new StockTotal(onHand, onHand > 0 ? decimal.Round(value / onHand, 4) : rows.Max(b => b.AverageCost.Amount), value, rows.Sum(b => b.ReorderLevel.Value));
    }

    /// <summary>What the other services have, so that nobody buys what can be transferred.</summary>
    private async Task<Dictionary<Guid, string?>> OthersAsync(Actor actor, BusinessArea? area, IReadOnlyList<StockItem> items,
        IReadOnlyDictionary<Guid, string> unitCodes, CancellationToken ct)
    {
        if (area is null || items.Count == 0)
        {
            return [];
        }

        var active = await areas.ActiveAsync(actor.TenantId, ct);
        var balances = (await stock.ListBalancesAsync(actor.BranchId, items.Select(i => i.ProductId).ToList(), ct)).ToLookup(b => b.ProductId);
        return items.ToDictionary(i => i.ProductId, i => Elsewhere(i, balances[i.ProductId], ServiceRules.Place(area, i.Areas, active), unitCodes));
    }

    private static string? Elsewhere(StockItem item, IEnumerable<StockBalance> balances, BusinessArea place, IReadOnlyDictionary<Guid, string> unitCodes) =>
        string.Join(", ", balances.Where(b => b.Area != place && b.OnHand != Quantity.Zero).OrderBy(b => b.Area)
            .Select(b => $"{BusinessAreas.Title(b.Area)} {OnHandText(item, b.OnHand.Value, unitCodes)}")) is { Length: > 0 } text ? text : null;

    private async Task<HashSet<Guid>> WithDescendantsAsync(Guid tenantId, IReadOnlyCollection<Guid> categoryIds, CancellationToken ct)
    {
        var all = await categories.ListAsync(tenantId, ct);
        return [.. categoryIds.SelectMany(id => CategoryTree.WithDescendants(all, id))];
    }
}

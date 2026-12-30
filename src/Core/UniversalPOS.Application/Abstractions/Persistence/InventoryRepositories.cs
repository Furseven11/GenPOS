using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Application.Abstractions.Persistence;

/// <summary>
/// Light read model of an active stock-type product: what stock screens need, without loading the whole product.
/// <paramref name="PackUnitId"/>/<paramref name="PackSize"/> is the product's largest pack size, if any.
/// </summary>
public sealed record StockItem(Guid ProductId, string Sku, string Name, Guid BaseUnitId, Guid? CategoryId, Guid? PackUnitId, decimal PackSize,
    BusinessArea Areas = BusinessArea.Store);

public enum StockStatusFilter
{
    All = 0,
    Low = 1,
    Out = 2,
    LowOrOut = 3,
}

/// <param name="Text">Words that must all appear in the product's search key (name, receipt name, SKU).</param>
/// <param name="CategoryIds">Only these categories; <see cref="Guid.Empty"/> in it stands for items without a category.</param>
/// <param name="LowFirst">Items that are out come first, then low ones, then the rest; by name within each.</param>
public sealed record StockQuery(
    Guid TenantId,
    Guid BranchId,
    string? Text,
    IReadOnlyCollection<Guid>? CategoryIds,
    StockStatusFilter Status,
    int Take,
    AreaFilter? Area = null,
    bool LowFirst = false);

public sealed record StockQueryRow(StockItem Item, decimal OnHand, decimal AverageCost, decimal Value, decimal ReorderLevel);

/// <param name="Matching">Rows matching the status filter (Rows holds at most Take of them).</param>
/// <param name="LowCount">Low items among those matching text and category, whatever the status filter.</param>
public sealed record StockQueryResult(IReadOnlyList<StockQueryRow> Rows, int Matching, int LowCount, int OutCount, decimal TotalValue);

public interface IStockRepository
{
    /// <summary>The stock list of a store, filtered, counted and paged in the database (fast with 20,000 items).</summary>
    Task<StockQueryResult> QueryStockAsync(StockQuery query, CancellationToken cancellationToken = default);

    /// <summary>Active stock-type products of the business, ordered by name; only <paramref name="productIds"/> when given.</summary>
    /// <param name="branch">Only what this branch sells or still has in stock; null = every branch's.</param>
    Task<IReadOnlyList<StockItem>> ListStockItemsAsync(Guid tenantId, IReadOnlyCollection<Guid>? productIds,
        CancellationToken cancellationToken = default, Guid? branch = null);

    /// <summary>Includes a balance staged in the current unit of work.</summary>
    Task<StockBalance?> GetBalanceAsync(Guid branchId, Guid productId, BusinessArea area, CancellationToken cancellationToken = default);

    /// <summary>Read-only balances of the store, one per product and service (all of them when <paramref name="productIds"/> is null); change balances got by <see cref="GetBalanceAsync"/>.</summary>
    Task<IReadOnlyList<StockBalance>> ListBalancesAsync(Guid branchId, IReadOnlyCollection<Guid>? productIds,
        CancellationToken cancellationToken = default);

    /// <param name="area">Only the stock of this service; null = all services.</param>
    Task<IReadOnlyList<StockMovement>> ListMovementsAsync(Guid branchId, Guid productId, BusinessArea? area, int take, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StockMovement>> ListMovementsByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CostLot>> ListCostLotsByDocumentAsync(Guid documentId, CancellationToken cancellationToken = default);

    void Add(StockBalance balance);

    void Add(StockMovement movement);

    void Add(CostLot lot);
}

public interface IStockDocumentRepository
{
    Task<StockDocument?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Newest first. Drafts of every device of the store are local, so only this device's drafts exist here.</summary>
    /// <param name="area">Only documents with an item this business lists, or without items; null = all.</param>
    Task<IReadOnlyList<StockDocument>> ListAsync(Guid branchId, bool includePosted, int take, AreaFilter? area = null,
        CancellationToken cancellationToken = default);

    void Add(StockDocument document);

    /// <summary>Deletes a draft (drafts never left the device).</summary>
    void Remove(StockDocument draft);
}

/// <summary>Per-device running numbers for documents (not BIR invoice series).</summary>
public interface IDocumentNumberer
{
    /// <summary>Returns e.g. <c>DLV-1A2B3C4D-000012</c>. Must run inside the unit of work that saves the document.</summary>
    Task<string> NextAsync(Guid branchId, Guid deviceId, string documentType, CancellationToken cancellationToken = default);
}

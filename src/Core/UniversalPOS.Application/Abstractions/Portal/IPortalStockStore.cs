namespace UniversalPOS.Application.Abstractions.Portal;

// Sprint 23: stock changed on the portal. It goes into the same numbered log as the tills' changes (docs/SPRINT-20.md), so
// every till of the store downloads it. Always scoped to one business.

public sealed record PortalStockItem(Guid ProductId, string Sku, string Name, string? Unit, bool IsActive, decimal OnHand, decimal AverageCost, decimal ReorderLevel);

/// <param name="Device">The till that made it, or null when it was made on the portal.</param>
/// <param name="Number">The portal document's number, when it was made there.</param>
public sealed record PortalStockEntry(Guid Id, DateTimeOffset At, string Type, decimal Delta, decimal UnitCost, string? Reason, string? Device, string? Number, Guid? DocumentId)
{
    /// <summary>The transfer between branches it belongs to.</summary>
    public Guid? TransferId { get; init; }
}

public sealed record PortalStockDocument(Guid Id, Guid StoreId, string Number, string Type, string? Supplier, string? Reference, string? Reason, string? Notes,
    DateTimeOffset PostedAt, Guid? ReversalOfId, string? ReversedBy);

public sealed record PortalStockDocumentLine(Guid MovementId, Guid ProductId, string Sku, string Name, string? Unit, decimal? QuantityEntered, decimal Delta,
    decimal UnitCost, Guid? UnitId, string Type)
{
    /// <summary>What the owner wrote about this line of a delivery, such as "box torn".</summary>
    public string? Remark { get; init; }

    /// <summary>The units with serial numbers it moved.</summary>
    public IReadOnlyList<string> Serials { get; init; } = [];
}

/// <param name="UnitCost">Cost of one base unit; null = the store's average cost at that moment.</param>
public sealed record PortalStockLinePost(Guid MovementId, Guid ProductId, string ProductName, string Type, decimal Delta, Guid UnitId, decimal QuantityEntered,
    decimal? UnitCost, string? Reason = null, Guid? ReversalOfId = null, string? Remark = null);

/// <param name="Id">Made with the form: sending the same form twice posts once.</param>
/// <param name="Owed">What it writes in the supplier's account, in the same transaction.</param>
/// <param name="Units">What happens to the units with serial numbers, in the same transaction; the document's number is filled in while saving.</param>
/// <param name="OnlyWithoutHistory">Opening stock: refused when an item already has stock changes in the store.</param>
public sealed record PortalStockPost(Guid Id, Guid TenantId, Guid StoreId, Guid UserId, string Type, string? Supplier, string? Reference, string? Reason,
    string? Notes, IReadOnlyList<PortalStockLinePost> Lines, Guid? ReversalOfId = null, bool OnlyWithoutHistory = false,
    IReadOnlyList<PortalSupplierLinePost>? Owed = null, IReadOnlyList<PortalSerialChange>? Units = null);

/// <param name="Problem">Why nothing was saved; null when it was.</param>
/// <param name="AlreadyPosted">The same form was already saved before; nothing was added.</param>
public sealed record PortalStockPosted(string? Number, string? Problem, bool AlreadyPosted = false);

public interface IPortalStockStore
{
    Task<(IReadOnlyList<PortalStockItem> Rows, int Total)> ItemsAsync(Guid tenantId, Guid storeId, PortalItemQuery query, bool lowOnly, int skip, int take,
        CancellationToken cancellationToken = default);

    Task<PortalStockItem?> ItemAsync(Guid tenantId, Guid storeId, Guid productId, CancellationToken cancellationToken = default);

    /// <summary>Newest first.</summary>
    Task<IReadOnlyList<PortalStockEntry>> HistoryAsync(Guid tenantId, Guid storeId, Guid productId, int max, CancellationToken cancellationToken = default);

    /// <summary>Documents made on the portal, newest first.</summary>
    Task<IReadOnlyList<PortalStockDocument>> DocumentsAsync(Guid tenantId, Guid? storeId, int max, CancellationToken cancellationToken = default);

    Task<(PortalStockDocument Document, IReadOnlyList<PortalStockDocumentLine> Lines)?> DocumentAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default);

    /// <summary>All of it or nothing, one business at a time, so the stock can't change between the check and the save.</summary>
    Task<PortalStockPosted> PostAsync(PortalStockPost post, DateTimeOffset at, CancellationToken cancellationToken = default);

    Task SetLevelAsync(Guid tenantId, Guid storeId, Guid productId, decimal level, DateTimeOffset at, CancellationToken cancellationToken = default);
}

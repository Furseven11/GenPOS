using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Abstractions.Portal;

// Sprint 23: stock changed on the portal. It goes into the same numbered log as the tills' changes (docs/SPRINT-20.md), so
// every till of the store downloads it. Always scoped to one business.

public sealed record PortalStockItem(Guid ProductId, string Sku, string Name, string? Unit, bool IsActive, decimal OnHand, decimal AverageCost, decimal ReorderLevel)
{
    /// <summary>What other services of the branch have of it (docs/SPRINT-39.md).</summary>
    public IReadOnlyList<PortalServiceStock> Others { get; init; } = [];
}

public sealed record PortalServiceStock(BusinessArea Service, decimal OnHand);

/// <param name="Device">The till that made it, or null when it was made on the portal.</param>
/// <param name="Number">The portal document's number, when it was made there.</param>
public sealed record PortalStockEntry(Guid Id, DateTimeOffset At, string Type, decimal Delta, decimal UnitCost, string? Reason, string? Device, string? Number, Guid? DocumentId)
{
    /// <summary>The transfer between branches it belongs to.</summary>
    public Guid? TransferId { get; init; }

    /// <summary>The service whose stock changed.</summary>
    public BusinessArea Service { get; init; } = BusinessArea.Store;
}

public sealed record PortalStockDocument(Guid Id, Guid StoreId, string Number, string Type, string? Supplier, string? Reference, string? Reason, string? Notes,
    DateTimeOffset PostedAt, Guid? ReversalOfId, string? ReversedBy)
{
    /// <summary>The service it was made in; null for one from before every service had its own stock.</summary>
    public BusinessArea? Service { get; init; }

    /// <summary>Where the goods went, for a transfer between two services.</summary>
    public BusinessArea? ToService { get; init; }
}

public sealed record PortalStockDocumentLine(Guid MovementId, Guid ProductId, string Sku, string Name, string? Unit, decimal? QuantityEntered, decimal Delta,
    decimal UnitCost, Guid? UnitId, string Type)
{
    /// <summary>What the owner wrote about this line of a delivery, such as "box torn".</summary>
    public string? Remark { get; init; }

    /// <summary>The units with serial numbers it moved.</summary>
    public IReadOnlyList<string> Serials { get; init; } = [];

    /// <summary>The expiration date these goods came in with.</summary>
    public DateOnly? ExpiresOn { get; init; }

    public BusinessArea Service { get; init; } = BusinessArea.Store;
}

/// <param name="Service">The service whose stock changes.</param>
/// <param name="UnitCost">Cost of one base unit; null = the service's average cost at that moment, or another service's when it has none.</param>
public sealed record PortalStockLinePost(Guid MovementId, Guid ProductId, string ProductName, BusinessArea Service, string Type, decimal Delta, Guid UnitId, decimal QuantityEntered,
    decimal? UnitCost, string? Reason = null, Guid? ReversalOfId = null, string? Remark = null)
{
    /// <summary>Goods that come in: the expiration date on the pack (docs/SPRINT-51.md).</summary>
    public DateOnly? ExpiresOn { get; init; }
}

/// <param name="Id">Made with the form: sending the same form twice posts once.</param>
/// <param name="Owed">What it writes in the supplier's account, in the same transaction.</param>
/// <param name="Units">What happens to the units with serial numbers, in the same transaction; the document's number is filled in while saving.</param>
/// <param name="OnlyWithoutHistory">Opening stock: refused when an item already has stock changes in the store.</param>
public sealed record PortalStockPost(Guid Id, Guid TenantId, Guid StoreId, Guid UserId, string Type, string? Supplier, string? Reference, string? Reason,
    string? Notes, IReadOnlyList<PortalStockLinePost> Lines, Guid? ReversalOfId = null, bool OnlyWithoutHistory = false,
    IReadOnlyList<PortalSupplierLinePost>? Owed = null, IReadOnlyList<PortalSerialChange>? Units = null, BusinessArea? Service = null, BusinessArea? ToService = null)
{
    /// <summary>The expiration date that is taken out with it; refused when it was closed meanwhile.</summary>
    public Guid? ClosesExpiry { get; init; }

    /// <summary>The branch's, for what has expired there today.</summary>
    public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Utc;
}

/// <param name="Problem">Why nothing was saved; null when it was.</param>
/// <param name="AlreadyPosted">The same form was already saved before; nothing was added.</param>
public sealed record PortalStockPosted(string? Number, string? Problem, bool AlreadyPosted = false);

public interface IPortalStockStore
{
    Task<(IReadOnlyList<PortalStockItem> Rows, int Total)> ItemsAsync(Guid tenantId, Guid storeId, PortalItemQuery query, bool lowOnly, int skip, int take,
        CancellationToken cancellationToken = default);

    /// <param name="service">Whose stock of it; null = all services of the branch together.</param>
    Task<PortalStockItem?> ItemAsync(Guid tenantId, Guid storeId, Guid productId, BusinessArea? service, CancellationToken cancellationToken = default);

    /// <summary>Newest first.</summary>
    Task<IReadOnlyList<PortalStockEntry>> HistoryAsync(Guid tenantId, Guid storeId, Guid productId, BusinessArea? service, int max, CancellationToken cancellationToken = default);

    /// <summary>What every service of a branch has of a product now; a service without a row never had any.</summary>
    Task<IReadOnlyList<PortalServiceStock>> ServicesAsync(Guid tenantId, Guid? storeId, Guid productId, CancellationToken cancellationToken = default);

    /// <summary>Documents made on the portal, newest first. One without a service is shown with every service.</summary>
    Task<IReadOnlyList<PortalStockDocument>> DocumentsAsync(Guid tenantId, Guid? storeId, BusinessArea? service, int max, CancellationToken cancellationToken = default);

    Task<(PortalStockDocument Document, IReadOnlyList<PortalStockDocumentLine> Lines)?> DocumentAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default);

    /// <summary>All of it or nothing, one business at a time, so the stock can't change between the check and the save.</summary>
    Task<PortalStockPosted> PostAsync(PortalStockPost post, DateTimeOffset at, CancellationToken cancellationToken = default);

    Task SetLevelAsync(Guid tenantId, Guid storeId, Guid productId, BusinessArea service, decimal level, DateTimeOffset at, CancellationToken cancellationToken = default);
}

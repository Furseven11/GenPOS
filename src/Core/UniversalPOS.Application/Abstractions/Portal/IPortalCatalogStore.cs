namespace UniversalPOS.Application.Abstractions.Portal;

// Sprint 10 Step 3: products and prices edited on the portal. The portal writes the server's master store
// (sync.master_records), which every device of the business downloads. Always scoped to one business.

public sealed record PortalProductRow(Guid Id, string Sku, string Name, string? CategoryName, string? Unit, bool IsActive, decimal? Price);

public sealed record PortalNamed(Guid Id, string Name);

public sealed record PortalPriceList(Guid Id, string Name, Guid? StoreId);

/// <summary>A price as the server holds it (append-only: a new price is a new record).</summary>
public sealed record PortalPrice(Guid Id, Guid PriceListId, Guid UnitId, decimal? Amount, DateTimeOffset EffectiveFrom, DateTimeOffset CreatedAt);

/// <summary>A master record to write. <paramref name="ExpectedVersion"/> 0 means "new"; otherwise the save only goes through
/// when the stored version is still that one (somebody else may have changed it meanwhile).</summary>
public sealed record PortalMasterWrite(string Kind, Guid Id, Guid? ParentId, long ExpectedVersion, long NewVersion, string PayloadJson);

public interface IPortalCatalogStore
{
    Task<(IReadOnlyList<PortalProductRow> Rows, int Total)> ProductsAsync(Guid tenantId, string? search, int skip, int take,
        CancellationToken cancellationToken = default);

    /// <summary>The product's payload and version as the server holds it, or null when it is not in this business.</summary>
    Task<(string PayloadJson, long RowVersion)?> ProductAsync(Guid tenantId, Guid productId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PortalPrice>> PricesAsync(Guid tenantId, Guid productId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PortalNamed>> CategoriesAsync(Guid tenantId, CancellationToken cancellationToken = default);

    /// <summary>Unit codes by id.</summary>
    Task<IReadOnlyDictionary<Guid, string>> UnitsAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PortalPriceList>> PriceListsAsync(Guid tenantId, CancellationToken cancellationToken = default);

    /// <summary>Writes all records in one transaction (and the product's portal list row). False when a version check failed.</summary>
    Task<bool> SaveAsync(Guid tenantId, Guid userId, IReadOnlyList<PortalMasterWrite> writes, DateTimeOffset at,
        CancellationToken cancellationToken = default);
}

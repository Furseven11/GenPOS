using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Abstractions.Portal;

// Sprint 10 Step 3: products and prices edited on the portal. The portal writes the server's master store
// (sync.master_records), which every device of the business downloads. Always scoped to one business.

public sealed record PortalProductRow(Guid Id, string Sku, string Name, string? CategoryName, string? Unit, bool IsActive, decimal? Price,
    IReadOnlyList<PortalQuantityPrice> QuantityPrices)
{
    /// <summary>Average cost of one <see cref="Unit"/>, over what the branches have in stock; null when no cost is known.</summary>
    public decimal? Cost { get; init; }

    /// <summary>The price is the service's own, not the first one.</summary>
    public bool OwnPrice { get; init; }

    /// <summary>The services that use it, without those the business doesn't have.</summary>
    public BusinessArea Areas { get; init; }

    /// <summary>The names of the branches that sell it; empty = all of them.</summary>
    public IReadOnlyList<string> OnlyIn { get; init; } = [];
}

/// <summary>From this quantity of the unit up, each costs this much.</summary>
/// <param name="Bundle">Exactly <paramref name="From"/> cost <paramref name="Price"/> together; otherwise each costs that from <paramref name="From"/> up.</param>
public sealed record PortalQuantityPrice(string Unit, decimal From, decimal Price, bool Bundle = false);

public sealed record PortalNamed(Guid Id, string Name)
{
    /// <summary>A category with the ones above it, "Animal feeds › Hog feeds"; null where only the name counts.</summary>
    public string? Path { get; init; }
}

/// <param name="Service">The prices of one service (docs/SPRINT-39.md); null = the first prices.</param>
public sealed record PortalPriceList(Guid Id, string Name, Guid? StoreId, BusinessArea? Service = null);

/// <summary>A price as the server holds it (append-only: a new price is a new record).</summary>
public sealed record PortalPrice(Guid Id, Guid PriceListId, Guid UnitId, decimal? Amount, DateTimeOffset EffectiveFrom, DateTimeOffset CreatedAt);

/// <summary>A master record to write. <paramref name="ExpectedVersion"/> 0 means "new"; otherwise the save only goes through
/// when the stored version is still that one (somebody else may have changed it meanwhile).</summary>
public sealed record PortalMasterWrite(string Kind, Guid Id, Guid? ParentId, long ExpectedVersion, long NewVersion, string PayloadJson);

/// <summary>One master record as the server holds it.</summary>
public sealed record PortalMasterRecord(Guid Id, long RowVersion, string PayloadJson);

/// <summary>A device's change that lost against the server's copy (server wins).</summary>
public sealed record PortalConflict(DateTimeOffset At, string Kind, Guid RecordId, string? RecordName, string? DeviceName, long DeviceVersion,
    long ServerVersion, string DevicePayloadJson);

/// <summary>What stands in the way of deleting a product, customer or supplier completely.</summary>
/// <param name="Used">A sale, stock change, delivery, balance or any other record of a counter names it.</param>
/// <param name="OnHand">Products: what is left in all branches together.</param>
public sealed record PortalUse(bool Used, decimal OnHand = 0);

/// <summary>The last e-wallet setup one counter uploaded, from before the setup was shared (docs/SPRINT-31.md).</summary>
public sealed record PortalCounterSetup(string DeviceName, DateTimeOffset At, string PayloadJson);

/// <summary>What one customer owes one store, or one store owes one supplier.</summary>
public sealed record PortalContactBalance(Guid ContactId, Guid StoreId, decimal Balance);

public sealed record PortalStoreBalance(string Store, decimal Balance);

/// <summary>Which products an item list shows.</summary>
/// <param name="Only">These products alone; null = all.</param>
/// <param name="Service">The service whose stock and price count (docs/SPRINT-39.md); null = all services of the branch together.</param>
/// <param name="Elsewhere">Products listed there although another service keeps them, by that service.</param>
public sealed record PortalItemQuery(string? Search, Guid? CategoryId, bool NoCategory, IReadOnlyCollection<Guid>? Only, BusinessArea? Service = null,
    IReadOnlyDictionary<BusinessArea, Guid[]>? Elsewhere = null)
{
    /// <summary>For the stock of one branch: what it doesn't sell, listed only while something is left.</summary>
    public IReadOnlyCollection<Guid> NotSoldHere { get; init; } = [];
}

public interface IPortalCatalogStore
{
    /// <summary>How many branches count for the plan.</summary>
    Task<int> ActiveBranchesAsync(Guid tenantId, CancellationToken cancellationToken = default);

    /// <param name="kind">customer or supplier.</param>
    /// <param name="contactId">null: all of them.</param>
    Task<IReadOnlyList<PortalContactBalance>> BalancesAsync(Guid tenantId, string kind, Guid? contactId, CancellationToken cancellationToken = default);

    /// <summary>The newest e-wallet setup of each counter that changed its own, newest first.</summary>
    Task<IReadOnlyList<PortalCounterSetup>> CounterSetupsAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PortalMasterRecord>> MasterAsync(Guid tenantId, string kind, CancellationToken cancellationToken = default);

    Task<PortalMasterRecord?> MasterAsync(Guid tenantId, string kind, Guid id, CancellationToken cancellationToken = default);

    /// <summary>The records the owner deleted. Every other method leaves them out.</summary>
    Task<IReadOnlyList<PortalMasterRecord>> DeletedAsync(Guid tenantId, string kind, CancellationToken cancellationToken = default);

    Task<PortalUse> UseAsync(Guid tenantId, string kind, Guid id, CancellationToken cancellationToken = default);

    /// <summary>Deletes one record (docs/SPRINT-28.md), all of it in one transaction.</summary>
    /// <param name="mark">What the devices download in place of the record, so that they delete it too.</param>
    /// <param name="erase">Never used: its rows go. Otherwise they stay for the old records, out of every list.</param>
    /// <param name="first">Records that pointed at it and no longer do.</param>
    /// <returns>False when something changed meanwhile, or when it is used after all; then nothing is deleted.</returns>
    Task<bool> DeleteAsync(Guid tenantId, Guid userId, PortalMasterWrite mark, bool erase, IReadOnlyList<PortalMasterWrite> first, DateTimeOffset at,
        CancellationToken cancellationToken = default);

    /// <summary>Newest first.</summary>
    Task<IReadOnlyList<PortalConflict>> ConflictsAsync(Guid tenantId, int max, CancellationToken cancellationToken = default);

    Task<(IReadOnlyList<PortalProductRow> Rows, int Total)> ProductsAsync(Guid tenantId, PortalItemQuery query, int skip, int take,
        CancellationToken cancellationToken = default);

    /// <summary>The product's payload and version as the server holds it, or null when it is not in this business.</summary>
    Task<(string PayloadJson, long RowVersion)?> ProductAsync(Guid tenantId, Guid productId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PortalPrice>> PricesAsync(Guid tenantId, Guid productId, CancellationToken cancellationToken = default);

    /// <summary>All quantity price rows ever set for the product, also the ones that no longer count (see <see cref="PriceBreaks.InForce"/>).</summary>
    Task<IReadOnlyList<PriceBreak>> PriceBreaksAsync(Guid tenantId, Guid productId, CancellationToken cancellationToken = default);

    /// <summary>The categories that products use, with null when some have none.</summary>
    /// <param name="only">Look at these products alone; null = all.</param>
    Task<IReadOnlySet<Guid?>> UsedCategoriesAsync(Guid tenantId, IReadOnlyCollection<Guid>? only, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PortalNamed>> CategoriesAsync(Guid tenantId, CancellationToken cancellationToken = default);

    /// <summary>Unit codes by id.</summary>
    Task<IReadOnlyDictionary<Guid, string>> UnitsAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PortalPriceList>> PriceListsAsync(Guid tenantId, CancellationToken cancellationToken = default);

    /// <summary>Writes all records in one transaction (and the product's portal list row). False when a version check failed.</summary>
    Task<bool> SaveAsync(Guid tenantId, Guid userId, IReadOnlyList<PortalMasterWrite> writes, DateTimeOffset at,
        CancellationToken cancellationToken = default);

    /// <summary>Adds a branch together with its services, in one transaction. False when the branch is there already.</summary>
    /// <param name="services">Every kind of selling, on or off (<c>platform.store_modules</c>).</param>
    Task<bool> AddBranchAsync(Guid tenantId, Guid userId, PortalMasterWrite branch, IReadOnlyDictionary<string, bool> services, DateTimeOffset at,
        CancellationToken cancellationToken = default);
}

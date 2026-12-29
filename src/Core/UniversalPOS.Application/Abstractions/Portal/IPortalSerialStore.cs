using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.Application.Abstractions.Portal;

// Sprint 38: serial numbers changed on the portal. They join the counters' own log (sync.store_events) and lookup table, so every
// counter of the branch downloads them like any other unit. Always scoped to one business.

/// <summary>What has to be true of a unit before a step is written. Checked under the business's locks.</summary>
public enum PortalSerialNeeds
{
    Nothing = 0,

    /// <summary>Comes in new: not in stock in any branch.</summary>
    NotInStock = 1,

    /// <summary>Arrives from another branch, whose own record may still be on its way: not in stock here.</summary>
    NotInStockHere = 2,

    InStockHere = 3,

    /// <summary>Written only while the unit is away or taken out; one that was sold meanwhile stays sold.</summary>
    Away = 4,
}

/// <param name="Party">The supplier or the other branch.</param>
public sealed record PortalSerialChange(Guid ProductId, string Sku, string ProductName, UnitSerial Serial, SerialEntryType Type, PortalSerialNeeds Needs,
    string? Party = null, string? Note = null);

/// <param name="StoreId">The branch whose units change.</param>
/// <param name="DocumentNumber">Null when the store gives the number while saving.</param>
public sealed record PortalSerialWrite(Guid StoreId, IReadOnlyList<PortalSerialChange> Changes, Guid? DocumentId = null, string? DocumentNumber = null);

public interface IPortalSerialStore
{
    /// <summary>Every step of the units that are, or may still be, at a branch; sold, sent and taken-out ones are left out.</summary>
    /// <param name="storeId">null: every branch.</param>
    /// <param name="text">Part of the serial, or of the product's name or SKU.</param>
    Task<IReadOnlyList<CloudSerialEntry>> HereAsync(Guid tenantId, Guid? storeId, Guid? productId, string? text, int maxUnits, CancellationToken cancellationToken = default);

    /// <summary>Every step of the units that changed last, wherever they are now.</summary>
    Task<IReadOnlyList<CloudSerialEntry>> LatestAsync(Guid tenantId, Guid? storeId, Guid? productId, string? text, int maxUnits, CancellationToken cancellationToken = default);

    /// <summary>Every step of one unit at one branch.</summary>
    Task<IReadOnlyList<CloudSerialEntry>> UnitAsync(Guid tenantId, Guid storeId, Guid productId, string serial, CancellationToken cancellationToken = default);

    /// <summary>Only the steps a stock document made.</summary>
    Task<IReadOnlyList<CloudSerialEntry>> OfDocumentAsync(Guid tenantId, Guid storeId, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>Changes the list of units only; the stock stays as it is.</summary>
    /// <exception cref="Application.Portal.PortalCatalogException">A unit is not where it has to be; nothing is saved.</exception>
    Task SaveAsync(Guid tenantId, PortalSerialWrite write, DateTimeOffset at, CancellationToken cancellationToken = default);
}

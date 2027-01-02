using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Reports;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Abstractions.Portal;

/// <summary>What the Inventory value report on the portal is made of (docs/SPRINT-52.md). Every query filters on the tenant of the signed-in owner.</summary>
public interface IPortalInventoryQueries
{
    /// <summary>The stock items that match, with what every service of the chosen branches has now and the stock changes from <paramref name="fromUtc"/> on.</summary>
    /// <param name="storeId">null: all branches.</param>
    Task<InventoryFacts> FactsAsync(Guid tenantId, Guid? storeId, PortalItemQuery query, DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);

    /// <summary>Every stock change of these products before <paramref name="toUtc"/>, in the order in which the server filed them.</summary>
    Task<IReadOnlyList<InventoryCostStep>> CostsAsync(Guid tenantId, Guid? storeId, IReadOnlyCollection<Guid> products, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);
}

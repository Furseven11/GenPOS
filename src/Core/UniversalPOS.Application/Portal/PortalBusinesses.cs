using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Licensing;

namespace UniversalPOS.Application.Portal;

/// <summary>
/// Which business a sale line or a product counts under, by the same rules as the app (docs/SPRINT-15.md): food is told by the
/// order on the sale, and on the Sell till the product tells Store from Computers and gadgets.
/// </summary>
public static class PortalBusinesses
{
    public static BusinessArea? Of(PortalReportTab tab) => tab switch
    {
        PortalReportTab.Store => BusinessArea.Store,
        PortalReportTab.Food => BusinessArea.Carinderia,
        PortalReportTab.FastFood => BusinessArea.FastFood,
        PortalReportTab.Gadgets => BusinessArea.Gadgets,
        _ => null,
    };

    /// <summary>The module a report is about; null = it is about the whole business.</summary>
    public static string? ModuleOf(PortalReportTab tab) => tab switch
    {
        PortalReportTab.Store => PlanFeatures.Store,
        PortalReportTab.Food => PlanFeatures.Food,
        PortalReportTab.FastFood => PlanFeatures.FastFood,
        PortalReportTab.Gadgets => PlanFeatures.Gadgets,
        PortalReportTab.EWallet => PlanFeatures.EServices,
        _ => null,
    };

    /// <summary>The businesses a product belongs to; a product uploaded by an app from before 0.27.0 goes by its type.</summary>
    public static BusinessArea AreasOf(PortalProductArea p)
    {
        ArgumentNullException.ThrowIfNull(p);
        if (Enum.TryParse<BusinessArea>(p.Areas, out var areas) && areas != BusinessArea.None && (areas & ~BusinessArea.All) == 0)
        {
            return areas;
        }

        return p.Type == "Menu" ? BusinessArea.Carinderia | BusinessArea.FastFood
            : p.SerialTracking is { Length: > 0 } and not "None" ? BusinessArea.Gadgets
            : BusinessArea.Store;
    }

    /// <summary>The businesses switched on for a store.</summary>
    public static BusinessArea Active(Func<string, bool> isOn)
    {
        ArgumentNullException.ThrowIfNull(isOn);
        return (isOn(PlanFeatures.Store) ? BusinessArea.Store : 0) | (isOn(PlanFeatures.Food) ? BusinessArea.Carinderia : 0)
            | (isOn(PlanFeatures.FastFood) ? BusinessArea.FastFood : 0) | (isOn(PlanFeatures.Gadgets) ? BusinessArea.Gadgets : 0);
    }

    /// <summary>The businesses that are on, by store: what the plan includes less what the portal or the store's own counters switched off.</summary>
    public static async Task<Dictionary<Guid, BusinessArea>> ActiveAsync(IAccountStore accounts, Guid tenantId, IReadOnlyList<PortalStore> stores,
        DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        var account = await accounts.ForTenantAsync(tenantId, cancellationToken);
        var off = (await accounts.StoreModulesOffAsync(tenantId, cancellationToken)).ToLookup(x => x.BranchId, x => x.Module);
        var chosen = await accounts.StoreServicesAsync(tenantId, cancellationToken);
        return stores.ToDictionary(s => s.Id,
            s => Active(m => (account?.Includes(m, now) ?? true) && !off[s.Id].Contains(m, StringComparer.Ordinal)) & chosen.GetValueOrDefault(s.Id, BusinessArea.All));
    }

    /// <summary>
    /// The one business a line counts under, so that the businesses add up to the total. As <see cref="SoldBy"/>: a product
    /// that belongs to both Store and Computers and gadgets is sold from the Store's stock and counts there.
    /// </summary>
    public static BusinessArea One(PortalSaleKind kind, BusinessArea activeInStore, BusinessArea product)
    {
        return kind switch
        {
            PortalSaleKind.FastFood => BusinessArea.FastFood,
            PortalSaleKind.Carinderia => BusinessArea.Carinderia,
            _ => ServiceRules.OnSellTill(activeInStore, product),
        };
    }

    /// <param name="active">The businesses that are on, by store.</param>
    public static PortalSoldBy SoldBy(BusinessArea business, IReadOnlyDictionary<Guid, BusinessArea> active, IReadOnlyDictionary<Guid, BusinessArea> products)
    {
        ArgumentNullException.ThrowIfNull(active);
        ArgumentNullException.ThrowIfNull(products);
        const BusinessArea both = BusinessArea.Store | BusinessArea.Gadgets;
        return new PortalSoldBy(business,
            active.Where(a => (a.Value & both) == BusinessArea.Gadgets).Select(a => a.Key).ToArray(),
            active.Where(a => (a.Value & both) == both).Select(a => a.Key).ToArray(),
            products.Where(p => (p.Value & both) == BusinessArea.Gadgets)
                .Select(p => p.Key).ToArray());
    }
}

/// <summary>One business in a period. Amounts are sales less returns; voided sales are left out.</summary>
public sealed record PortalBusinessView(BusinessArea Business, int Sales, decimal Net, decimal Vat, decimal Cost, decimal Commission,
    IReadOnlyList<PortalSoldProduct> Products, IReadOnlyList<PortalStockRow> Stock)
{
    /// <summary>As on Profit and payments: sales less VAT, cost and delivery commission.</summary>
    public decimal GrossProfit => Net - Vat - Cost - Commission;
}

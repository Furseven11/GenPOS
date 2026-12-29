using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Licensing;

namespace UniversalPOS.Application.Catalog;

/// <summary>Which products each business of the store lists (docs/SPRINT-15.md).</summary>
public sealed class BusinessAreas(LicenceGate licences, IFoodSettingsRepository foodSettings)
{
    /// <summary>The filter for one business, or null (no filter) when no business was asked for.</summary>
    public async Task<AreaFilter?> FilterAsync(Guid tenantId, BusinessArea? area, CancellationToken cancellationToken = default) =>
        area is null or BusinessArea.None
            ? null
            : new AreaFilter(area.Value, Active(await licences.ModulesAsync(foodSettings, tenantId, cancellationToken)));

    /// <summary>The services that are on for this branch, on this device.</summary>
    public async Task<BusinessArea> ActiveAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Active(await licences.ModulesAsync(foodSettings, tenantId, cancellationToken));

    /// <summary>The businesses that are on for this store.</summary>
    public static BusinessArea Active(ActiveModules modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        return (modules.Store ? BusinessArea.Store : 0) | (modules.Food ? BusinessArea.Carinderia : 0)
            | (modules.FastFood ? BusinessArea.FastFood : 0) | (modules.Gadgets ? BusinessArea.Gadgets : 0);
    }

    public static string Title(BusinessArea area) => area switch
    {
        BusinessArea.Store => "Store",
        BusinessArea.Carinderia => "Carinderia",
        BusinessArea.FastFood => "Fast food & café",
        BusinessArea.Gadgets => "Computers & gadgets",
        _ => "All",
    };

    /// <summary>The single businesses in <paramref name="areas"/>, in menu order.</summary>
    public static IEnumerable<BusinessArea> Each(BusinessArea areas) =>
        new[] { BusinessArea.Store, BusinessArea.Carinderia, BusinessArea.FastFood, BusinessArea.Gadgets }.Where(a => (areas & a) != 0);
}

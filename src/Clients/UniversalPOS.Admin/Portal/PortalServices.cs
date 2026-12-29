using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Portal;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Admin.Portal;

/// <summary>The item filter in an address: <c>service=gadgets</c> (the same words as the report tabs), <c>category=id</c> or <c>category=none</c>.</summary>
public static class PortalServices
{
    public const string NoCategory = "none";

    private static readonly IReadOnlyDictionary<BusinessArea, string> Keys = new Dictionary<BusinessArea, string>
    {
        [BusinessArea.Store] = "store", [BusinessArea.Carinderia] = "food", [BusinessArea.FastFood] = "fastfood", [BusinessArea.Gadgets] = "gadgets",
    };

    /// <summary>For the list filter of js/portal.js.</summary>
    public static string KeyList(BusinessArea services) => string.Join(' ', BusinessAreas.Each(services).Select(Key));

    public static string Key(BusinessArea service) => Keys[service];

    public static BusinessArea? Read(string? key) =>
        Keys.FirstOrDefault(k => string.Equals(k.Value, key, StringComparison.OrdinalIgnoreCase)) is { Value: not null } found ? found.Key : null;

    public static PortalItemFilter Filter(string? search, string? category, string? service) =>
        new(Address.Text(search), Address.Id(category), category == NoCategory, Read(service));

    /// <summary>The filter as the end of an address, starting with &amp;; empty when nothing is chosen.</summary>
    public static string Query(PortalItemFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return (filter.Service is { } s ? "&service=" + Key(s) : string.Empty)
            + (filter.NoCategory ? "&category=" + NoCategory : filter.CategoryId is { } c ? "&category=" + c : string.Empty)
            + (filter.Search is { } q ? "&q=" + Uri.EscapeDataString(q) : string.Empty);
    }

    public static string Icon(BusinessArea service) => service switch
    {
        BusinessArea.Carinderia => "carinderia",
        BusinessArea.FastFood => "drinks",
        BusinessArea.Gadgets => "computer",
        _ => "sell",
    };
}

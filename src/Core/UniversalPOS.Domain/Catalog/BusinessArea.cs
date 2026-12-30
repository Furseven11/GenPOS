namespace UniversalPOS.Domain.Catalog;

/// <summary>
/// The businesses a store can run side by side, each with its own place in the app (docs/SPRINT-15.md). A product belongs to
/// one or more of them. Since docs/SPRINT-39.md each one keeps its own stock and may have its own prices; receipt numbers are shared.
/// </summary>
[Flags]
public enum BusinessArea
{
    None = 0,
    Store = 1,
    Carinderia = 2,
    FastFood = 4,
    Gadgets = 8,

    All = Store | Carinderia | FastFood | Gadgets,
}

/// <summary>
/// Which products one business lists: its own, and those that belong to none of the businesses that are on (so nothing
/// disappears when a business is switched off, and a store with one business lists everything).
/// </summary>
/// <param name="Show">The business (or businesses) being looked at.</param>
/// <param name="Active">Every business that is on for this store.</param>
public sealed record AreaFilter(BusinessArea Show, BusinessArea Active)
{
    public bool Includes(BusinessArea areas) => (areas & Show) != 0 || (areas & Active) == 0;
}

/// <summary>
/// Which service (business of a branch) keeps the stock and the price of a product (docs/SPRINT-39.md). The server's
/// <c>reporting.home_service</c> follows the same rules.
/// </summary>
public static class ServiceRules
{
    private const BusinessArea SellTill = BusinessArea.Store | BusinessArea.Gadgets;

    /// <summary>One service, not none and not several.</summary>
    public static bool IsOne(BusinessArea area) => area is BusinessArea.Store or BusinessArea.Carinderia or BusinessArea.FastFood or BusinessArea.Gadgets;

    /// <summary>
    /// Where a product's stock is when nobody said which service: the Store when it is sold there, else the first service that uses it.
    /// Services that are off for the branch count only when the product has no other.
    /// </summary>
    public static BusinessArea Home(BusinessArea areas, BusinessArea active = BusinessArea.All)
    {
        var usable = areas & active & BusinessArea.All;
        usable = usable == 0 ? areas & BusinessArea.All : usable;
        return usable == 0 ? BusinessArea.Store : (BusinessArea)((int)usable & -(int)usable);
    }

    /// <summary>The service whose stock and price count for a product that is looked at, received or sold in <paramref name="service"/>.</summary>
    public static BusinessArea Place(BusinessArea? service, BusinessArea areas, BusinessArea active = BusinessArea.All) =>
        service is { } s && IsOne(s) && (areas & s) != 0 ? s : Home(areas, active);

    /// <summary>
    /// Where goods that arrive in <paramref name="service"/> are kept: there, even when the product was not used there before. An item no
    /// active service uses stays where its stock is.
    /// </summary>
    public static BusinessArea Receives(BusinessArea? service, BusinessArea areas, BusinessArea active = BusinessArea.All) =>
        service is { } s && IsOne(s) && (areas & active) != 0 ? s : Place(service, areas, active);

    /// <summary>The Sell screen serves two services: an item of both counts under the Store.</summary>
    public static BusinessArea OnSellTill(BusinessArea active, BusinessArea areas) => (active & SellTill) switch
    {
        BusinessArea.Gadgets => BusinessArea.Gadgets,
        SellTill => (areas & SellTill) == BusinessArea.Gadgets ? BusinessArea.Gadgets : BusinessArea.Store,
        _ => BusinessArea.Store,
    };
}

namespace UniversalPOS.Domain.Catalog;

/// <summary>
/// The businesses a store can run side by side, each with its own place in the app (docs/SPRINT-15.md). A product belongs to
/// one or more of them. This only decides where a product is listed: records, stock and receipt numbers are shared.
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

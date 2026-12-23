namespace UniversalPOS.Domain.Licensing;

/// <summary>What one store sells, as answered on "What does this store sell?" (docs/SPRINT-12.md §1).</summary>
public sealed record StoreModuleChoice(bool Store, bool Food, bool FastFood, bool EServices, bool Gadgets = false)
{
    public bool SellsSomething => Store || Food || FastFood || Gadgets;
}

/// <summary>Business setting <c>modules</c>: the answer of each store. A store that is not listed was never asked.</summary>
public sealed record StoreModuleSettings(IReadOnlyDictionary<Guid, StoreModuleChoice> Stores)
{
    public const string Key = "modules";
}

/// <summary>The modules that work on this device right now: bought, on for the store, and chosen.</summary>
public sealed record ActiveModules(bool Store, bool Food, bool FastFood, bool EServices, bool Recipes, bool Gadgets = false)
{
    /// <summary>The Sell screen: grocery and store selling, or computers and gadgets.</summary>
    public bool Sell => Store || Gadgets;

    public bool AnyFood => Food || FastFood;
}

namespace UniversalPOS.Domain.Licensing;

/// <summary>What one store sells, as answered on "What does this store sell?" (docs/SPRINT-12.md §1).</summary>
public sealed record StoreModuleChoice(bool Store, bool Food, bool FastFood, bool EServices)
{
    public bool SellsSomething => Store || Food || FastFood;
}

/// <summary>Business setting <c>modules</c>: the answer of each store. A store that is not listed was never asked.</summary>
public sealed record StoreModuleSettings(IReadOnlyDictionary<Guid, StoreModuleChoice> Stores)
{
    public const string Key = "modules";
}

/// <summary>The modules that work on this device right now: bought, on for the store, and chosen.</summary>
public sealed record ActiveModules(bool Store, bool Food, bool FastFood, bool EServices, bool Recipes)
{
    public bool AnyFood => Food || FastFood;
}

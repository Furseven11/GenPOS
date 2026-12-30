using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Admin.Portal;

/// <summary>Examples in the forms, taken from what the open service deals in. Without a service: a store's.</summary>
internal static class ServiceWords
{
    /// <summary>Dishes and ingredients: no brand, no quantity prices.</summary>
    public static bool IsFood(BusinessArea? service) => service is BusinessArea.Carinderia or BusinessArea.FastFood;

    public static string Packs(BusinessArea? service) => service switch
    {
        BusinessArea.Carinderia => "1 tray of 30 or 1 sack of 25 kilos",
        BusinessArea.FastFood => "1 box of 50 or 1 pack of 12",
        BusinessArea.Gadgets => "1 box of 10 or 1 pack of 4",
        _ => "1 box of 24 or 1 sack of 50 kilos",
    };

    public static string Pack(BusinessArea? service) => service is BusinessArea.Gadgets or BusinessArea.FastFood ? "a box" : "a box or sack";

    public static string One(BusinessArea? service) => service switch
    {
        BusinessArea.Carinderia => "one tray",
        BusinessArea.FastFood => "one box",
        BusinessArea.Gadgets => "one laptop",
        _ => "one sack",
    };
}

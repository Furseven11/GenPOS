namespace UniversalPOS.Admin.Portal;

/// <summary>
/// The owner's icon set (wwwroot/icons), the same files as in the POS app. They are shown exactly as they came: never redraw
/// or recolour them. A name that is not here is a plain sign of the Material Symbols font (arrows, close, download).
/// </summary>
public static class IconSet
{
    /// <summary>Navy and orange, on white and light places.</summary>
    public const string Light = "light";

    /// <summary>White and orange, on navy and blue places.</summary>
    public const string Dark = "dark";

    /// <summary>On its own blue block, inside a <c>.tile</c>.</summary>
    public const string Tile = "tile";

    public static readonly IReadOnlySet<string> Names = new HashSet<string>(StringComparer.Ordinal)
    {
        "add", "approve", "backup", "bills", "carinderia", "cash_drawer", "customers", "delete", "discount", "drinks", "edit", "ewallet",
        "expenses", "home", "lock", "offline", "online", "print", "products", "readings", "receipt", "refund", "reports", "scan", "search",
        "sell", "settings", "staff", "stock", "success", "suppliers", "sync", "utang", "void", "warning",
    };

    /// <summary>The file under wwwroot, or null when the set has no such icon.</summary>
    public static string? File(string name, string look) => !Names.Contains(name) ? null : look switch
    {
        Dark => $"icons/ic_{name}_dark.svg",
        Tile => $"icons/tile_{name}.svg",
        _ => $"icons/ic_{name}.svg",
    };
}

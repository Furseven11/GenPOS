namespace UniversalPOS.Admin.Portal;

/// <param name="Central">Only on plans with central management (products and staff on the portal).</param>
public sealed record PortalMenuItem(string Group, string Name, string Href, string Icon, bool Central = false, string Words = "");

/// <summary>
/// The portal's places, in one list: the side menu, the page name in the top bar and the quick search (Ctrl K) all use it.
/// Business types carry the same names as in the POS app.
/// </summary>
public static class PortalMenu
{
    public static readonly IReadOnlyList<PortalMenuItem> Pages =
    [
        new("Overview", "Dashboard", "", "dashboard", Words: "home totals today"),
        new("Overview", "Sales", "sales", "receipt_long", Words: "receipts voids benta"),
        new("Overview", "Reports", "reports", "bar_chart", Words: "profit"),
        new("Manage", "Products", "products", "inventory_2", true, "prices items presyo"),
        new("Manage", "Staff", "staff", "badge", true, "cashiers users roles pin password"),
        new("Stores", "Stores and modules", "modules", "storefront", Words: "carinderia fast food computers gadgets switch on off"),
        new("Stores", "Devices", "devices", "point_of_sale", Words: "tills phones plan code block"),
        new("Stores", "Install the app", "install", "download", Words: "installer download setup apk android windows exe phone pc update"),
        new("Stores", "Support access", "support-access", "visibility", Words: "provider help allow privacy records"),
        new("Stores", "Set-aside records", "devices/parked", "report", Words: "problems errors"),
    ];

    /// <summary>Report pages by subject, for the report menu and the quick search.</summary>
    public static readonly IReadOnlyList<PortalMenuItem> Reports =
    [
        new("Money", "Profit & payments", "reports?tab=money", "payments", Words: "cost gross monthly file csv accountant"),
        new("Money", "Expenses", "reports?tab=expenses", "account_balance_wallet", Words: "gastos"),
        new("Money", "Z-readings", "reports?tab=readings", "receipt_long", Words: "end of day grand total"),
        new("Stock", "Stock", "reports?tab=stock", "inventory_2", Words: "low reorder on hand"),
        new("Stock", "Transfers", "reports?tab=transfers", "local_shipping", Words: "between stores"),
        new("Accounts", "Utang", "reports?tab=utang", "group", Words: "customers credit balance"),
        new("Accounts", "Payables", "reports?tab=payables", "account_balance", Words: "suppliers owe"),
        new("By business", "Store", "reports?tab=store", "storefront", Words: "sari-sari grocery goods sold products best sellers"),
        new("By business", "Carinderia", "reports?tab=food", "restaurant", Words: "ulam dishes order type delivery"),
        new("By business", "Fast food & café", "reports?tab=fastfood", "local_cafe", Words: "burger coffee drinks order type"),
        new("By business", "Computers & gadgets", "reports?tab=gadgets", "computer", Words: "serial imei warranty claims lenders reservations"),
        new("By business", "E-wallet & bills", "reports?tab=ewallet", "smartphone", Words: "gcash load"),
    ];

    /// <summary>Things to do, for the quick search only.</summary>
    public static readonly IReadOnlyList<PortalMenuItem> Actions =
    [
        new("Do", "Add a person", "staff/new", "person_add", true, "cashier staff new"),
        new("Do", "Add a device", "devices#add", "smartphone", Words: "code link new till"),
        new("Do", "See lost edits", "changes", "history", true, "conflicts"),
    ];

    /// <summary>The menu entry a page belongs to: the longest address that the path starts with.</summary>
    public static PortalMenuItem? For(string relativePath)
    {
        var path = relativePath.Split('?', '#')[0].Trim('/').ToLowerInvariant();
        if (path == "changes")
        {
            path = "staff";
        }

        return Pages.Where(p => p.Href == path || (p.Href.Length > 0 && path.StartsWith(p.Href + "/", StringComparison.Ordinal)))
            .MaxBy(p => p.Href.Length);
    }

    public static string Initials(string name)
    {
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return words.Length == 0 ? "?" : string.Concat(words.Length == 1 ? [words[0][..1]] : new[] { words[0][..1], words[^1][..1] }).ToUpperInvariant();
    }
}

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
        new("Overview", "Dashboard", "", "home", Words: "home totals today"),
        new("Overview", "Profit", "profit", "cash_drawer", Words: "tubo kita earnings income cost margin branch counter business"),
        new("Overview", "Sales", "sales", "receipt", Words: "receipts voids benta"),
        new("Overview", "Reports", "reports", "reports", Words: "profit"),
        new("Manage", "Products", "products", "products", true, "prices items presyo"),
        new("Manage", "Stock", "stock", "stock", true, "inventory on hand low count correct"),
        new("Manage", "Receive delivery", "stock/receive", "suppliers", true, "supplier purchase incoming stock in"),
        new("Manage", "Customers", "customers", "customers", true, "utang credit limit terms suki phone"),
        new("Manage", "Suppliers", "suppliers", "bills", true, "vendors contact terms"),
        new("Manage", "Staff", "staff", "staff", true, "cashiers users roles pin password"),
        new("Stores", "My stores", "stores", "home", Words: "branches overview devices tills"),
        new("Stores", "Stores and modules", "modules", "settings", Words: "carinderia fast food computers gadgets switch on off"),
        new("Stores", "Devices", "devices", "point_of_sale", Words: "tills phones plan code block"),
        new("Stores", "Install the app", "install", "download", Words: "installer download setup apk android windows exe phone pc update"),
        new("Stores", "Support access", "support-access", "approve", Words: "provider help allow privacy records"),
        new("Stores", "Set-aside records", "devices/parked", "warning", Words: "problems errors"),
    ];

    /// <summary>Report pages by subject, for the report menu and the quick search.</summary>
    public static readonly IReadOnlyList<PortalMenuItem> Reports =
    [
        new("Money", "Profit & payments", "reports?tab=money", "cash_drawer", Words: "cost gross monthly file csv accountant"),
        new("Money", "Expenses", "reports?tab=expenses", "expenses", Words: "gastos"),
        new("Money", "Z-readings", "reports?tab=readings", "readings", Words: "end of day grand total"),
        new("Stock", "Stock", "reports?tab=stock", "stock", Words: "low reorder on hand"),
        new("Stock", "Transfers", "reports?tab=transfers", "suppliers", Words: "between stores"),
        new("Accounts", "Utang", "reports?tab=utang", "utang", Words: "customers credit balance"),
        new("Accounts", "Payables", "reports?tab=payables", "bills", Words: "suppliers owe"),
        new("By business", "Store", "reports?tab=store", "sell", Words: "sari-sari grocery goods sold products best sellers"),
        new("By business", "Carinderia", "reports?tab=food", "carinderia", Words: "ulam dishes order type delivery"),
        new("By business", "Fast food & café", "reports?tab=fastfood", "drinks", Words: "burger coffee drinks order type"),
        new("By business", "Computers & gadgets", "reports?tab=gadgets", "computer", Words: "serial imei warranty claims lenders reservations"),
        new("By business", "E-wallet & bills", "reports?tab=ewallet", "ewallet", Words: "gcash load"),
    ];

    /// <summary>Things to do, for the quick search only.</summary>
    public static readonly IReadOnlyList<PortalMenuItem> Actions =
    [
        new("Do", "Add a product", "products/new", "add", true, "item new"),
        new("Do", "Stock changes made here", "stock/changes", "readings", true, "deliveries corrections cancel"),
        new("Do", "Add a customer", "customers/new", "add", true, "utang credit new"),
        new("Do", "Add a supplier", "suppliers/new", "add", true, "vendor new"),
        new("Do", "Add a person", "staff/new", "add", true, "cashier staff new"),
        new("Do", "Add a device", "devices#add", "add", Words: "code link new till"),
        new("Do", "See lost edits", "changes", "readings", true, "conflicts"),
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

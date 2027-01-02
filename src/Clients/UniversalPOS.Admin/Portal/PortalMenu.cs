using Microsoft.AspNetCore.WebUtilities;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Portal;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Admin.Portal;

/// <param name="Central">Only on plans with central management (products and staff on the portal).</param>
public sealed record PortalMenuItem(string Group, string Name, string Href, string Icon, bool Central = false, string Words = "");

/// <summary>
/// The portal's places, in one list: the side menu, the page name in the top bar and the quick search (Ctrl K) all use it.
/// Business types carry the same names as in the POS app.
/// </summary>
public static class PortalMenu
{
    /// <summary>Under this heading the side menu shows each service with its own products, stock and reports, as the app does.</summary>
    public const string Manage = "Manage";

    public const string EWalletSetup = "ewallet";

    /// <summary>Units with a serial number (docs/SPRINT-38.md), under Computers and gadgets.</summary>
    public const string Serials = "serials";

    /// <summary>Only in the menu of a business with two or more branches or services.</summary>
    public const string Transfers = "transfers";

    /// <summary>The settings of each counter (docs/SPRINT-40.md); a service with settings of its own has them under it too.</summary>
    public const string Settings = "settings";

    /// <summary>Orders customers send from a poster's QR code (docs/SPRINT-48.md), under the Store.</summary>
    public const string QrOrders = "qr-orders";

    /// <summary>Every service has its own; under "Whole business" all of them together.</summary>
    public const string Sales = "sales";

    /// <summary>The Inventory value report (docs/SPRINT-52.md): every service has its own; under "Whole business" all of them together.</summary>
    public const string Inventory = "inventory";

    /// <summary>The Delivery report (docs/SPRINT-54.md): also one for every service and one for the whole business.</summary>
    public const string Deliveries = "deliveries";

    /// <summary>E-wallet and bills has no products or stock of its own: its wallets and fees (docs/SPRINT-31.md), and its report.</summary>
    public static readonly IReadOnlyList<PortalMenuItem> EWallet =
    [
        new("E-wallet & bills", "Wallets & fees", EWalletSetup, "ewallet", true),
        new("E-wallet & bills", "Reports", "reports?tab=ewallet", "reports"),
    ];

    /// <summary>Whether an address is about E-wallet and bills.</summary>
    public static bool IsEWallet(string relativePath)
    {
        var parts = relativePath.Split('#')[0].Split('?', 2);
        return parts[0].Trim('/').ToLowerInvariant() switch
        {
            EWalletSetup => true,
            "reports" => QueryHelpers.ParseQuery(parts.ElementAtOrDefault(1)).GetValueOrDefault("tab") == "ewallet",
            _ => false,
        };
    }

    public static readonly IReadOnlyList<PortalMenuItem> Pages =
    [
        new("Overview", "Home", "", "home", Words: "dashboard totals today"),
        new("Overview", "Profit", "profit", "cash_drawer", Words: "tubo kita earnings income cost margin branch counter business"),
        new(Manage, "Products", "products", "products", true, "prices items presyo"),
        new(Manage, "Categories", "categories", "discount", true, "groups kinds of products delete"),
        new(Manage, "Brands", "brands", "discount", true, "makers tatak delete"),
        new(Manage, "Receive delivery", "stock/receive", "suppliers", true, "supplier purchase incoming stock in"),
        new(Manage, "Stock", "stock", "stock", true, "inventory on hand low count correct"),
        new(Manage, "Transfers", Transfers, "sync", true, "send stock between branches services move goods receive missing padala lipat"),
        new(Manage, "Wallets & fees", EWalletSetup, "ewallet", true, "e-wallet gcash maya load bills biller commission cash-in cash-out setup"),
        new("Whole business", "All sales", Sales, "receipt", Words: "receipts voids benta"),
        new("Whole business", "Inventory value", Inventory, "stock", Words: "stock worth cost beginning ending count variance actual capital puhunan imbentaryo"),
        new("Whole business", "Delivery report", Deliveries, "readings", Words: "suppliers received goods purchases payables dr si padala bili"),
        new("Whole business", "Customers & utang", "customers", "customers", true, "credit limit terms suki phone"),
        new("Whole business", "Suppliers", "suppliers", "bills", true, "vendors contact terms"),
        new("Whole business", "Staff", "staff", "staff", true, "cashiers users roles pin password"),
        new("Whole business", "All reports", "reports", "reports", Words: "profit"),
        new("Branches", "My branches", "stores", "home", Words: "stores overview devices tills counters"),
        new("Branches", "Branches and modules", "modules", "settings", Words: "carinderia fast food computers gadgets switch on off"),
        new("Branches", "Counters", "devices", "point_of_sale", Words: "devices tills phones plan code block"),
        new("Branches", "Counter settings", Settings, "settings", true, "printer receipt lock pin sign-in shift drawer discount footer kitchen ticket device till setup"),
        new("Branches", "Logs", "logs", "search", Words: "activity history audit trail who did what sign-in void sync error counter device"),
        new("Branches", "Install the app", "install", "download", Words: "installer download setup apk android windows exe phone pc update"),
        new("Branches", "Support access", "support-access", "approve", Words: "provider help allow privacy records"),
        new("Branches", "Set-aside records", "devices/parked", "warning", Words: "problems errors"),
    ];

    /// <summary>Report pages by subject, for the report menu and the quick search.</summary>
    public static readonly IReadOnlyList<PortalMenuItem> Reports =
    [
        new("Money", "Profit & payments", "reports?tab=money", "cash_drawer", Words: "cost gross monthly file csv accountant"),
        new("Money", "Expenses", "reports?tab=expenses", "expenses", Words: "gastos"),
        new("Money", "Z-readings", "reports?tab=readings", "readings", Words: "end of day grand total"),
        new("Stock", "Stock", "reports?tab=stock", "stock", Words: "low reorder on hand"),
        new("Stock", "Transfers", "reports?tab=transfers", "suppliers", Words: "between branches stores"),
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
        new("Do", "Add a category", "categories/new", "add", true, "group new"),
        new("Do", "Add a brand", "brands/new", "add", true, "maker new"),
        new("Do", "Stock changes made here", "stock/changes", "readings", true, "deliveries corrections cancel"),
        new("Do", "Expiring soon", "stock/expiring", "stock", true, "expired expiry expiration date best before take out"),
        new("Do", "Transfer stock", "transfers/new", "add", true, "send another branch service new move goods lipat"),
        new("Do", "Add a customer", "customers/new", "add", true, "utang credit new"),
        new("Do", "Add a supplier", "suppliers/new", "add", true, "vendor new"),
        new("Do", "Add a person", "staff/new", "add", true, "cashier staff new"),
        new("Do", "Add a branch", "stores/new", "add", Words: "store new place"),
        new("Do", "Add a counter", "devices#add", "add", Words: "device code link new till"),
        new("Do", "Your profile", "profile", "staff", Words: "name email change password account"),
        new("Do", "Remembered devices", "remembered-devices", "lock", Words: "authenticator code sign in out everywhere browser trust security"),
        new("Do", "See lost edits", "changes", "readings", true, "conflicts"),
    ];

    /// <summary>"Add a product to Store": every service has its own (docs/SPRINT-44.md).</summary>
    public static IEnumerable<PortalMenuItem> AddProduct(IReadOnlyList<BusinessArea> services)
    {
        ArgumentNullException.ThrowIfNull(services);
        const string words = "add item new product";
        return services.Count > 1
            ? services.Select(s => new PortalMenuItem("Do", "Add a product to " + BusinessAreas.Title(s), ServiceHere.In("products/new", s), "add", true, words))
            : [new("Do", "Add a product", "products/new", "add", true, words)];
    }

    /// <summary>The same tools in the same order under every service, each with only what belongs to it (docs/SPRINT-39.md).</summary>
    public static IReadOnlyList<PortalMenuItem> Tools(BusinessArea service)
    {
        var (name, key) = (BusinessAreas.Title(service), PortalServices.Key(service));
        List<PortalMenuItem> tools =
        [
            new(name, "Products", "products?service=" + key, "products", true, "prices items"),
            new(name, "Categories", "categories?service=" + key, "discount", true, "groups kinds"),
            new(name, "Receive delivery", "stock/receive?service=" + key, "suppliers", true, "supplier purchase incoming stock in"),
            new(name, "Delivery report", Deliveries + "?service=" + key, "readings", Words: "suppliers received goods purchases dr si"),
            new(name, "Stock", "stock?service=" + key, "stock", true, "on hand low"),
            new(name, "Inventory value", Inventory + "?service=" + key, "reports", Words: "stock worth cost beginning ending count variance imbentaryo"),
            new(name, "Transfers", Transfers + "?service=" + key, "sync", true, "move send goods lipat"),
            new(name, "Sales", Sales + "?service=" + key, "receipt", Words: "receipts voids benta"),
            new(name, "Reports", "reports?tab=" + key, "reports", Words: "sold profit"),
        ];
        if (service == BusinessArea.Gadgets)
        {
            tools.Insert(5, new(name, "Serial numbers", Serials, "scan", true, "serial imei sn unit find history warranty"));
        }

        if (service == BusinessArea.Store)
        {
            tools.Insert(7, new(name, "QR orders", QrOrders, "scan", true, "advance order online poster pick-up customers code link"));
        }

        if (CounterSettingWords.PartOf(service) is not null)
        {
            tools.Add(new(name, "Settings", Settings + "?service=" + key, "settings", true, "counter setup"));
        }

        return tools;
    }

    /// <summary>The service an address is about, or null.</summary>
    public static BusinessArea? ServiceOf(string relativePath)
    {
        var parts = relativePath.Split('#')[0].Split('?', 2);
        var query = QueryHelpers.ParseQuery(parts.ElementAtOrDefault(1));
        return parts[0].Split('/')[0].ToLowerInvariant() switch
        {
            "products" or "categories" or "brands" or "stock" or Inventory or Deliveries or Transfers or Sales or Settings => PortalServices.Read(query.GetValueOrDefault("service")),
            "reports" => PortalServices.Read(query.GetValueOrDefault("tab")),
            Serials => BusinessArea.Gadgets,
            QrOrders => BusinessArea.Store,
            _ => null,
        };
    }

    /// <summary>Pages that a service has for itself. A business with one service is always in it there.</summary>
    public static bool IsOfService(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        return relativePath.Split('?', '#')[0].Split('/')[0].ToLowerInvariant() is "products" or "categories" or "brands" or "stock" or Inventory or Deliveries or Transfers or Sales or Serials;
    }

    /// <summary>Whether a tool of a service is the one an address is about; brands stand under Categories.</summary>
    public static bool IsAt(PortalMenuItem tool, string relativePath)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(relativePath);
        var at = For(relativePath)?.Href ?? relativePath.Split('/', '?', '#')[0];
        return tool.Href.Split('?')[0] == (at == "brands" ? "categories" : at);
    }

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

using System.Globalization;
using System.Text;
using UniversalPOS.Application.Navigation;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Search;

/// <summary>What a search result points at; the app picks the icon from it.</summary>
public enum SearchHitKind
{
    Screen = 1,
    Setting = 2,
    Product = 3,
    Customer = 4,
    Supplier = 5,
    Service = 6,
}

/// <summary>
/// One line of the header search. <see cref="Destination"/> is the screen key the app opens (the same keys the menus
/// use); <see cref="Id"/> is the record to open on that screen, and <see cref="Mode"/> an optional screen mode.
/// </summary>
public sealed record SearchHit(SearchHitKind Kind, string Title, string Detail, string Destination, Guid? Id = null, string? Mode = null);

/// <summary>
/// A screen or setting the header search can open. <paramref name="AnyOf"/> lists the permissions that show it
/// (any one is enough; empty = everyone signed in). Showing a place is not access: every screen re-checks its own
/// permissions in the Application layer.
/// </summary>
public sealed record SearchPlace(SearchHitKind Kind, string Title, string Section, string Destination, string Keywords,
    IReadOnlyList<string> AnyOf, string? Mode = null)
{
    public bool VisibleTo(Func<string, bool> has) => AnyOf.Count == 0 || AnyOf.Any(has);
}

/// <summary>
/// The screens and settings of the app, with the words people use for them (English and Tagalog), so the header search
/// finds "printer", "utang", "z reading" or "gcash" as well as products, customers and suppliers.
/// </summary>
public static class SearchPlaces
{
    // Screen keys, the same as the app's navigation routes.
    public const string Home = "home";
    public const string ReportsBirMode = "bir";

    private static readonly string[] Everyone = [];

    /// <summary>The words people use for the tool of a service.</summary>
    private static readonly Dictionary<ServiceTool, string> ToolWords = new()
    {
        [ServiceTool.Products] = "products items goods menu dishes supplies price change price add product sold out",
        [ServiceTool.Categories] = "categories category groups sub-category",
        [ServiceTool.Receive] = "receive delivery deliveries receiving stock in supplier dating",
        [ServiceTool.Stock] = "stock inventory imbentaryo add stock count low transfer lipat",
        [ServiceTool.Orders] = "orders open orders claims repairs quotations",
        [ServiceTool.Sales] = "sales history receipts today's sales benta",
        [ServiceTool.Reports] = "reports sales profit benta kita",
        [ServiceTool.Settings] = "settings setup options recipes add-ons",
    };

    public static IReadOnlyList<SearchPlace> All { get; } =
    [
        // Menu screens
        Screen("Home", "home dashboard start overview greeting", Home, Everyone),
        Screen("Sell", "till checkout cashier cart benta tinda pos register scan barcode order", "till", [Permissions.SalesSell]),
        Screen("Store", "store grocery sari-sari tindahan service", "store", Everyone),
        Screen("Carinderia", "carinderia restaurant food ulam karinderya service", "carinderia", Everyone),
        Screen("Fast food & café", "fast food burger coffee cafe kape service", "fastfood", Everyone),
        Screen("Computers & gadgets", "computers gadgets laptop phone cellphone service", "gadgets", Everyone),

        // The tools of each service, with the same names as in the menu
        .. ServiceMenu.All.SelectMany(s => s.Tools.Select(t => Screen($"{s.Title} › {t.Title}", ToolWords[t.Tool], t.Route, [.. t.AnyOf]))),
        Screen("Fast food order", "fast food burger coffee cafe kape order counter pay first meal combo", "fastorder", [Permissions.SalesSell]),
        Screen("Ready list", "ready list preparing claimed pick up order number late orders", "readylist", [Permissions.SalesSell]),
        Screen("All sales", "sales history receipts transactions benta today's sales void return refund reprint", "sales", [Permissions.SalesSell]),
        Screen("E-wallet & bills", "e-wallet ewallet gcash maya paymaya cash in cash out load eload prepaid bills payment bayad meralco water internet bank transfer instapay pesonet services padala",
            "services", [Permissions.ServicesSell]),
        Screen("All products", "products items catalog paninda price prices sku barcode list", "products", Everyone),
        Screen("All stock", "stock inventory on hand imbentaryo low stock out of stock reorder", "stock", [Permissions.InventoryView]),
        Screen("Customers & utang", "customers utang credit suki balance collect payment ledger statement of account", "customers", [Permissions.CustomersView]),
        Screen("Cash drawer", "cash drawer shift open shift close shift cash in cash out no sale pera kaha float count", "cashdrawer", [Permissions.SalesSell]),
        Screen("Suppliers", "suppliers supplier vendors payables owe pay supplier", "suppliers", [Permissions.SuppliersView]),
        Screen("Expenses", "expenses gastos spending bills rent electricity utilities", "expenses", [Permissions.ExpensesRecord]),
        Screen("All reports", "reports dashboard kita income profit sales report analytics charts", "dashboard", [Permissions.ReportsView]),
        Screen("App settings", "settings options setup configuration preferences", "settings", Everyone),

        // Actions and screens opened from other screens
        Screen("Price check", "price check presyo magkano scan barcode lookup", "pricecheck", Everyone),
        Screen("Add product", "add product new product new item create bagong paninda", "productedit", [Permissions.CatalogManage]),
        Screen("Stock history", "history receive stock delivery deliveries adjustment adjust count stock take inventory count damage spoilage",
            "stockdocuments", [Permissions.InventoryReceive, Permissions.InventoryAdjust, Permissions.InventoryCount]),
        Screen("Count stock", "count stock take inventory count imbentaryo bilang", "stockdocuments", [Permissions.InventoryCount], "count"),
        Screen("Transfers between branches", "move transfer transfers stock transfer send to branch store padala receive from branch on the way lipat",
            "transfers", [Permissions.InventoryView]),
        Screen("Serial numbers", "serial numbers serial sn imei unit lookup find warranty check who bought sold twice", "serials", [Permissions.SalesSell]),
        Screen("Claims and repairs", "claims claim warranty repair repairs job order rma defective sira ayos service unit replace swap", "jobs", [Permissions.SalesSell]),
        Screen("Quotations and PC builds", "quotation quotations quote pc build builds computer set package packages price list estimate", "quotations",
            [Permissions.SalesSell]),
        Screen("Reservations and pre-orders", "reservation reservations reserve pre-order preorder deposit downpayment down payment layaway hold", "reservations",
            [Permissions.SalesSell]),
        Screen("Installments", "installment installments hulugan home credit billease lender bank receivable owes", "installments", [Permissions.InstallmentsManage]),
        Screen("Open a sack (repack)", "open sack repack tingi retail kilo bigas rice feeds", "opensack", [Permissions.InventoryAdjust]),
        Screen("Purchase orders", "purchase orders po order from supplier restock", "purchaseorders", [Permissions.PurchasesManage, Permissions.SuppliersView]),
        Screen("X- and Z-readings", "x reading z reading readings end of day eod close day z counter", "readings", [Permissions.ReadingsX, Permissions.ReadingsZ]),
        Screen("Detailed reports", "reports detailed sales by product sales by cashier export", "reports", [Permissions.ReportsView]),
        Screen("BIR backend reports and monthly sales export", "bir reports backend monthly sales export tax vat summary", "reports",
            [Permissions.BirReports], ReportsBirMode),
        Screen("Wallets", "wallet wallets float balance top up gcash maya load wallet bills app", "servicewallets", [Permissions.ServicesSell, Permissions.ServicesManage]),
        Screen("Today's menu", "today's menu ulam available sold out carinderia restaurant food", "todaysmenu", [Permissions.FoodMenuAvailability]),

        // Settings
        Setting("Categories, brands and units", "categories category brands brand units unit kilo sack tray pack", "catalogsetup", [Permissions.CatalogManage]),
        Setting("Import or export products (CSV)", "import export csv excel spreadsheet products upload", "catalogcsv", [Permissions.CatalogManage]),
        Setting("Food service, add-ons and set meals", "food add-ons addons set meals service charge dine in take out carinderia restaurant", "foodsettings",
            [Permissions.FoodSettingsEdit]),
        Setting("Fast food & café setup", "fast food cafe setup order letter late minutes kitchen ticket menu board", "fastsetup", [Permissions.FoodSettingsEdit]),
        Setting("Menu board", "menu board tiles arrange order favorites categories fast food cafe", "menuboard", [Permissions.FoodSettingsEdit]),
        Setting("Meals", "meals meal combo set upsize side drink fast food", "meals", [Permissions.FoodSettingsEdit]),
        Setting("Computers and gadgets setup", "computers gadgets setup lenders pc parts slots deposit rule quotation days salesperson", "gadgetsettings",
            [Permissions.BusinessEdit]),
        Setting("Recipes and ingredients", "recipes recipe ingredients sangkap costing food cost", "recipes", [Permissions.CatalogManage]),
        Setting("Users", "users cashiers staff employees accounts pin add user", "users", [Permissions.UsersManage]),
        Setting("Unlock users", "unlock locked users lockout pin", "lockedusers", [Permissions.SecurityUnlockUser, Permissions.UsersManage]),
        Setting("Roles and permissions", "roles permissions access rights manager cashier", "roles", [Permissions.RolesManage]),
        Setting("Business and branches", "business stores store branch branches name address tin", "business", [Permissions.BusinessEdit, Permissions.BranchesManage]),
        Setting("What does this branch sell?", "modules module sell grocery sari-sari carinderia restaurant fast food cafe coffee e-wallet turn on off screens",
            "storemodules", [Permissions.BusinessEdit]),
        Setting("Security settings", "security auto lock lockout pin attempts discount limit approval", "securitysettings", [Permissions.SettingsEdit]),
        Setting("Receipt printer", "printer receipt printer print bluetooth usb network paper 58mm 80mm", "printersettings", [Permissions.SettingsEdit]),
        Setting("BIR registration and SC/PWD discounts", "bir registration ptu min accreditation senior citizen pwd solo parent naac discount vat tax",
            "birregistration", [Permissions.SettingsEdit]),
        Setting("BIR records (e-journal, totals, discount register)", "bir records e-journal ejournal grand total discount register audit", "records", Everyone),
        Setting("Audit log", "audit log history activity who changed", "auditlog", [Permissions.AuditView]),
        Setting("Backup, restore and move to another device", "backup back up restore move transfer copy usb file another device new phone recover import",
            "backup", [Permissions.BackupExport, Permissions.BackupRestore]),
        Setting("Cloud account", "cloud account link sync online backup", "cloudaccount", [Permissions.BusinessLink]),
        Setting("Transfer or reset this device", "transfer move this device terminal counter to another branch account owner reset factory start fresh new wipe",
            "devicetransfer", [Permissions.BusinessLink]),
        Setting("Sync with the cloud", "sync upload cloud server online waiting not synced records", "sync", Everyone),
        Setting("App updates", "app update updates new version upgrade install download check for updates", "settings", Everyone),
        Setting("PIN, password and fingerprint", "change my pin or password finger print fingerprint unlock account credentials", "changecredentials", Everyone),
    ];

    /// <summary>The places that match every word of <paramref name="text"/>, best match first.</summary>
    public static IReadOnlyList<SearchPlace> Match(string? text, Func<string, bool> has, int take = 6, Func<string, bool>? shown = null)
    {
        ArgumentNullException.ThrowIfNull(has);
        var words = Words(text);
        if (words.Count == 0)
        {
            return [];
        }

        return All
            .Where(p => p.VisibleTo(has) && shown?.Invoke(p.Destination) != false)
            .Select(p => (Place: p, Score: Score(p, words)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Place.Kind)
            .ThenBy(x => x.Place.Title, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(1, take))
            .Select(x => x.Place)
            .ToList();
    }

    /// <summary>0 when a word of the query matches nothing; higher when the words hit the title.</summary>
    private static int Score(SearchPlace place, IReadOnlyList<string> query)
    {
        var title = Words(place.Title);
        var keywords = Words(place.Keywords);
        var total = 0;
        foreach (var q in query)
        {
            var best = 0;
            foreach (var w in title)
            {
                best = Math.Max(best, w == q ? 10 : w.StartsWith(q, StringComparison.Ordinal) ? 8 : 0);
            }

            foreach (var w in keywords)
            {
                best = Math.Max(best, w == q ? 6 : w.StartsWith(q, StringComparison.Ordinal) ? 4 : 0);
            }

            if (best == 0)
            {
                return 0;
            }

            total += best;
        }

        // The whole query at the start of the title ranks first ("pri" → Price check before Receipt printer).
        var joined = string.Join(' ', query);
        if (string.Join(' ', title).StartsWith(joined, StringComparison.Ordinal))
        {
            total += 5;
        }

        return total;
    }

    /// <summary>Lower-case words without accents or punctuation ("Today's" → "todays", "E-wallet" → "e", "wallet", "ewallet").</summary>
    public static IReadOnlyList<string> Words(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var plain = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark || c is '\'' or '’')
            {
                continue;
            }

            plain.Append(char.IsLetterOrDigit(c) || c == '-' ? char.ToLowerInvariant(c) : ' ');
        }

        var words = new List<string>();
        foreach (var token in plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = token.Split('-', StringSplitOptions.RemoveEmptyEntries);
            words.AddRange(parts);
            if (parts.Length > 1)
            {
                words.Add(string.Concat(parts));
            }
        }

        return words;
    }

    private static SearchPlace Screen(string title, string keywords, string destination, string[] anyOf, string? mode = null) =>
        new(SearchHitKind.Screen, title, "Screen", destination, keywords, anyOf, mode);

    private static SearchPlace Setting(string title, string keywords, string destination, string[] anyOf) =>
        new(SearchHitKind.Setting, title, "Settings", destination, keywords, anyOf);
}

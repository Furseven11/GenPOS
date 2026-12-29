using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.EServices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Navigation;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Domain.EServices;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Search;

/// <summary>
/// The search box in the app header: one query over screens and settings, products, customers, suppliers and the
/// store's e-wallet/load/bills services. Records come only from the lists the user may already open; each list
/// re-checks its permission, and nothing is changed.
/// </summary>
public sealed class AppSearchHandler(
    IAuthorizationService authorization,
    ICurrentSession session,
    ProductLookup products,
    CustomerHandler customers,
    SupplierHandler suppliers,
    ServiceHandler services,
    Licensing.StoreModulesHandler storeModules,
    Inventory.StockTransferQueries transfers)
{
    /// <summary>Records are searched from this many characters; screens and settings from the first.</summary>
    public const int MinRecordQuery = 2;

    public const int PlacesTake = 6;
    public const int ProductsTake = 6;
    public const int PeopleTake = 4;

    // Screen keys of the record screens (the same as the app's routes).
    public const string ProductScreen = "productedit";
    public const string CustomerScreen = "customer";
    public const string SupplierScreen = "supplier";
    public const string ServicesScreen = "services";

    public async Task<IReadOnlyList<SearchHit>> SearchAsync(string? text, CancellationToken cancellationToken = default)
    {
        authorization.RequireSignedIn();
        var query = text?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            return [];
        }

        var current = session.Current;
        bool Has(string permission) => current?.Has(permission) == true;

        // Screens of what this store doesn't sell stay out of the results (docs/SPRINT-12.md §1).
        var modules = await storeModules.ActiveAsync(cancellationToken);
        var otherStores = (await transfers.OtherStoresAsync(cancellationToken)).Count > 0;
        bool Shown(string screen) => (ServiceMenu.Find(screen)?.Service.Key ?? screen) switch
        {
            "till" => modules.Sell,
            "store" => modules.Store,
            "carinderia" => modules.Food,
            "fastfood" => modules.FastFood,
            "gadgets" => modules.Gadgets,
            "ewallet" => modules.EServices,
            "serials" or "jobs" or "quotations" or "reservations" or "installments" or "gadgetsettings" => modules.Gadgets,
            "services" or "servicewallets" => modules.EServices,
            "fastorder" or "readylist" or "fastsetup" or "menuboard" or "meals" => modules.FastFood,
            "recipes" => modules.Recipes && modules.AnyFood,
            "todaysmenu" => modules.AnyFood,
            "transfers" => otherStores,
            _ => true,
        };

        var hits = new List<SearchHit>();
        hits.AddRange(SearchPlaces.Match(query, Has, PlacesTake, Shown)
            .Select(p => new SearchHit(p.Kind, p.Title, p.Section, p.Destination, null, p.Mode)));
        if (query.Length < MinRecordQuery)
        {
            return hits;
        }

        foreach (var p in await products.SearchAsync(query, take: ProductsTake, cancellationToken: cancellationToken))
        {
            var price = p.Price is { } amount ? $" · ₱{amount:N2} / {p.UnitCode}" : string.Empty;
            hits.Add(new SearchHit(SearchHitKind.Product, p.Name, $"Product · {p.Sku}{price}", ProductScreen, p.Id));
        }

        if (Has(Permissions.CustomersView))
        {
            foreach (var c in await customers.SearchAsync(query, PeopleTake, cancellationToken))
            {
                var owes = c.Balance > 0 ? $" · owes ₱{c.Balance:N2}" : string.Empty;
                hits.Add(new SearchHit(SearchHitKind.Customer, c.Name, $"Customer · {c.Code}{owes}", CustomerScreen, c.Id));
            }
        }

        if (Has(Permissions.SuppliersView))
        {
            foreach (var s in await suppliers.SearchAsync(query, PeopleTake, cancellationToken))
            {
                hits.Add(new SearchHit(SearchHitKind.Supplier, s.Name, $"Supplier · {s.Code}", SupplierScreen, s.Id));
            }
        }

        if (Has(Permissions.ServicesSell) && modules.EServices)
        {
            var settings = await services.GetSettingsAsync(cancellationToken);
            hits.AddRange(MatchServices(settings.Providers, query).Take(PeopleTake)
                .Select(p => new SearchHit(SearchHitKind.Service, p.Name, $"E-wallet & bills · {KindText(p.Kind)}", ServicesScreen)));
        }

        return hits;
    }

    /// <summary>Opens a product straight away when a scanner types its barcode into the search box and presses Enter.</summary>
    public async Task<SearchHit?> FindBarcodeAsync(string? text, CancellationToken cancellationToken = default)
    {
        var code = text?.Trim() ?? string.Empty;
        if (code.Length < 6 || code.Contains(' ', StringComparison.Ordinal))
        {
            return null;
        }

        var found = await products.FindByBarcodeAsync(code, cancellationToken);
        return found is null
            ? null
            : new SearchHit(SearchHitKind.Product, found.Name, $"Product · {found.Sku}", ProductScreen, found.ProductId);
    }

    public static IEnumerable<EServiceProvider> MatchServices(IEnumerable<EServiceProvider> providers, string query)
    {
        var words = SearchPlaces.Words(query);
        return providers.Where(p => p.Active && words.Count > 0 && words.All(q =>
            SearchPlaces.Words($"{p.Name} {p.Code} {KindText(p.Kind)}").Any(w => w.StartsWith(q, StringComparison.Ordinal))));
    }

    private static string KindText(ServiceKind kind) => kind switch
    {
        ServiceKind.CashIn => "cash-in",
        ServiceKind.CashOut => "cash-out",
        ServiceKind.BankTransfer => "bank transfer",
        ServiceKind.Load => "load",
        ServiceKind.Bills => "bills",
        _ => "service",
    };
}

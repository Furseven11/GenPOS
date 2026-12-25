using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Resources.Styles;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Licensing;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.Services.Ui;

/// <summary>
/// State of the app frame shared by every signed-in screen: sidebar menu, store, user, clock and version.
/// One instance for the app (<see cref="Current"/>) so the ControlTemplate can reach it without a page view model.
/// Menu visibility only; every command re-checks its permission in the Application layer.
/// </summary>
public sealed partial class AppChrome : ObservableObject
{
    public const string ProductName = "TindahanMate POS";

    /// <summary>The logo (Resources/Images/brand_mark.svg; MAUI turns it into a PNG at build).</summary>
    public const string LogoImage = "brand_mark.png";

    public const string Maker = "by Fourseventechnology.com";
    public const string Tagline = "Your trusted partner in every sale.";

    private const string YourBusinesses = "Your businesses";
    private const string WholeBusiness = "Whole business";

    private readonly ICurrentSession _session;
    private readonly CommandRunner _runner;
    private readonly INavigator _navigator;
    private IDispatcherTimer? _clock;
    private TimeZoneInfo _zone = TimeZoneInfo.Local;

    /// <summary>What this store sells (docs/SPRINT-12.md §1); the menu shows only those screens.</summary>
    private ActiveModules _modules = new(true, false, false, true, false);

    /// <summary>Carinderia was switched off (e.g. on the portal) while orders were still open: they can be finished.</summary>
    private bool _openOrdersLeft;

    /// <summary>Computers and gadgets was switched off while claims or deposits were still open: they can be finished.</summary>
    private bool _gadgetsLeft;

    /// <summary>The menu row being opened, until its screen sits on Home: it stays lit while the old screens are dropped.</summary>
    private string? _opening;

    public AppChrome(ICurrentSession session, CommandRunner runner, IAppEnvironment environment, INavigator navigator)
    {
        _session = session;
        _runner = runner;
        _navigator = navigator;
        Version = $"v{environment.DisplayVersion}";
        Items =
        [
            new NavItem(Icons.Home, "Home", "home", _ => true),

            // A store with one kind of business sells straight from the menu; with more, each business has its own Sell.
            new NavItem(Icons.PointOfSale, "Sell", Routes.Till, s => OnlyBusiness is BusinessArea.Store or BusinessArea.Gadgets && s.Has(Permissions.SalesSell)),
            new NavItem(Icons.PointOfSale, "Take orders", Routes.FoodTill, s => OnlyBusiness is BusinessArea.Carinderia && s.Has(Permissions.SalesSell),
                location: BusinessHub.Carinderia.SellLocation),
            new NavItem(Icons.PointOfSale, "Take orders", Routes.FastOrder, s => OnlyBusiness is BusinessArea.FastFood && s.Has(Permissions.SalesSell)),

            // One screen per business (docs/SPRINT-15.md): its products, supplies, stock, reports and settings.
            .. BusinessHub.All.Select(h => new NavItem(h.Icon, h.Title, h.Route, _ => ShowsHub(h.Area), YourBusinesses)),
            new NavItem(Icons.CurrencyExchange, "E-wallet & bills", Routes.Services, s => _modules.EServices && s.Has(Permissions.ServicesSell), YourBusinesses),

            // Shared by every business: one set of sales, customers, cash and suppliers.
            new NavItem(Icons.ReceiptLong, "Sales", Routes.Sales, s => s.Has(Permissions.SalesSell), WholeBusiness),
            new NavItem(Icons.Group, "Customers & utang", Routes.Customers, s => s.Has(Permissions.CustomersView), WholeBusiness),
            new NavItem(Icons.Payments, "Cash drawer", Routes.CashDrawer, s => s.Has(Permissions.SalesSell), WholeBusiness),
            new NavItem(Icons.LocalShipping, "Suppliers", Routes.Suppliers, s => s.Has(Permissions.SuppliersView), WholeBusiness),
            new NavItem(Icons.AccountBalanceWallet, "Expenses", Routes.Expenses, s => s.Has(Permissions.ExpensesRecord), WholeBusiness),
            new NavItem(Icons.Inventory2, "All products", Routes.Products, _ => OnlyBusiness is null, WholeBusiness),
            new NavItem(Icons.StackedBarChart, "All stock", Routes.Stock, s => OnlyBusiness is null && s.Has(Permissions.InventoryView), WholeBusiness),
            new NavItem(Icons.Monitoring, "Reports", Routes.Dashboard, s => s.Has(Permissions.ReportsView), WholeBusiness),
            new NavItem(Icons.Settings, "Settings", Routes.Settings, _ => true, WholeBusiness),
        ];
        Current = this;
        _session.Changed += (_, _) => MainThread.BeginInvokeOnMainThread(() => _ = RefreshAsync());
        Tick();
    }

    /// <summary>The app's frame state; set when the DI container creates it at startup.</summary>
    public static AppChrome? Current { get; private set; }

    public string Name => ProductName;

    public string By => Maker;

    public string Slogan => Tagline;

    public string Version { get; }

    public ObservableCollection<NavItem> Items { get; }

    [ObservableProperty]
    public partial string StoreName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string UserName { get; set; } = string.Empty;

    /// <summary>Role names at this store ("Manager"); shown in the profile menu.</summary>
    [ObservableProperty]
    public partial string RoleText { get; set; } = string.Empty;

    /// <summary>One or two letters for the round profile button ("MM" for Mara Manager).</summary>
    [ObservableProperty]
    public partial string Initials { get; set; } = string.Empty;

    /// <summary>Date and time in the store's time zone: "Sat, Dec 19, 2026 · 10:21 PM".</summary>
    [ObservableProperty]
    public partial string Clock { get; set; } = string.Empty;

    /// <summary>Time only ("10:21 PM") for narrow top bars.</summary>
    [ObservableProperty]
    public partial string ClockTime { get; set; } = string.Empty;

    /// <summary>
    /// Set by the sign-in screen once Home is ready to show; the frame of the first screen fades in once, then clears it.
    /// </summary>
    public bool PlayEntrance { get; set; }

    /// <summary>
    /// Starts the one header clock for the whole app (later calls do nothing, so switching screens never adds timers).
    /// It wakes at the start of each minute, so the time is never more than a moment behind.
    /// </summary>
    public void StartClock(IDispatcher dispatcher)
    {
        if (_clock is not null)
        {
            return;
        }

        _clock = dispatcher.CreateTimer();
        _clock.IsRepeating = true;
        _clock.Tick += (_, _) => Tick();
        Tick();
        _clock.Start();
    }

    private void Tick()
    {
        var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, _zone);
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        Clock = now.ToString("ddd, MMM d, yyyy · h:mm tt", culture);
        ClockTime = now.ToString("h:mm tt", culture);
        if (_clock is not null)
        {
            // Next tick just after the minute changes.
            _clock.Interval = TimeSpan.FromSeconds(60 - now.Second) + TimeSpan.FromMilliseconds(200);
        }
    }

    /// <summary>The store's time zone ("Asia/Manila"); falls back to the device's zone when unknown.</summary>
    private void UseTimeZone(string? id)
    {
        _zone = !string.IsNullOrWhiteSpace(id) && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : TimeZoneInfo.Local;
        Tick();
    }

    private static string InitialsOf(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => string.Empty,
            1 => parts[0][..1].ToUpperInvariant(),
            _ => string.Concat(parts[0][..1], parts[^1][..1]).ToUpperInvariant(),
        };
    }

    /// <summary>What this store sells right now.</summary>
    public ActiveModules Modules => _modules;

    /// <summary>The businesses that are on, in menu order.</summary>
    public IReadOnlyList<BusinessHub> Businesses => [.. BusinessHub.All.Where(h => (BusinessAreas.Active(_modules) & h.Area) != 0)];

    /// <summary>The business of a store that has exactly one; null with none or several.</summary>
    public BusinessArea? OnlyBusiness => Businesses is [var only] ? only.Area : null;

    /// <summary>The screen "Start selling" opens: the first kind of selling that is on.</summary>
    public string SellLocation => Businesses is [var first, ..] ? first.SellLocation : _modules.EServices ? Routes.Services : Routes.Till;

    private bool ShowsHub(BusinessArea area) => (BusinessAreas.Active(_modules) & area) != 0
        || (area == BusinessArea.Carinderia && _openOrdersLeft) || (area == BusinessArea.Gadgets && _gadgetsLeft);

    /// <summary>Shows the menu items of what this store sells (also called after the choice or the food settings are saved).</summary>
    public async Task RefreshModulesAsync()
    {
        var current = _session.Current;
        if (current is null)
        {
            return;
        }

        var (modules, _) = await _runner.RunAsync((sp, _) => sp.GetRequiredService<UniversalPOS.Application.Licensing.StoreModulesHandler>().ActiveAsync());
        _modules = modules ?? _modules;
        _openOrdersLeft = false;
        if (!_modules.Food && current.Has(Permissions.FoodOrders))
        {
            var (orders, _) = await _runner.RunAsync((sp, _) => sp.GetRequiredService<UniversalPOS.Application.Food.OpenOrderHandler>().ListAsync());
            _openOrdersLeft = orders is { Count: > 0 };
        }

        _gadgetsLeft = false;
        if (!_modules.Gadgets && current.Has(Permissions.SalesSell))
        {
            var (left, _) = await _runner.RunAsync<object>(async (sp, _) =>
                (await sp.GetRequiredService<UniversalPOS.Application.Gadgets.JobHandler>().ListAsync(take: 1)).Count > 0
                || (await sp.GetRequiredService<UniversalPOS.Application.Gadgets.ReservationHandler>().ListAsync(take: 1)).Count > 0);
            _gadgetsLeft = left is true;
        }

        ShowItems(current);
    }

    /// <summary>Shows the rows this user may open here; the first row of a group carries the group's name.</summary>
    private void ShowItems(SessionInfo? current)
    {
        string? group = null;
        foreach (var item in Items)
        {
            item.IsVisible = current is not null && item.Visible(current);
            if (item.IsVisible)
            {
                item.Heading = item.Group != group ? item.Group : null;
                group = item.Group;
            }
        }
    }

    /// <summary>Re-reads the user, store and which menu items they may see.</summary>
    public async Task RefreshAsync()
    {
        var current = _session.Current;
        UserName = current is null ? string.Empty : current.DisplayName;
        Initials = InitialsOf(UserName);
        ShowItems(current);

        if (current is null)
        {
            StoreName = string.Empty;
            RoleText = string.Empty;
            return;
        }

        var (loaded, _) = await _runner.RunAsync(async (sp, _) =>
            (await sp.GetRequiredService<GetCurrentBusinessHandler>().HandleAsync(),
             await sp.GetRequiredService<CurrentUserProfileHandler>().GetAsync()));
        await RefreshModulesAsync();
        if (loaded.Item1 is { } summary)
        {
            StoreName = summary.BranchName;
            UseTimeZone(summary.TimeZone);
        }

        RoleText = loaded.Item2 is { } profile
            ? (profile.RoleText.Length > 0 ? profile.RoleText : current.IsOwner ? "Owner" : string.Empty)
            : string.Empty;
    }

    /// <summary>
    /// Marks the menu item of the screen on show. <paramref name="location"/> is the whole path ("//home/carinderia/stock"):
    /// a screen opened from a business keeps that business lit.
    /// </summary>
    public void SetActive(string? location)
    {
        var route = _opening ?? RowFor(Segments(location));
        foreach (var item in Items)
        {
            item.IsActive = route is not null && string.Equals(item.Route, route, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string[] Segments(string? location) =>
        (location ?? string.Empty).Split('?')[0].Split('/', StringSplitOptions.RemoveEmptyEntries);

    private string? RowFor(string[] path)
    {
        if (path.FirstOrDefault(s => BusinessHub.All.Any(h => string.Equals(h.Route, s, StringComparison.OrdinalIgnoreCase))) is { } hub)
        {
            return hub;
        }

        var route = path.LastOrDefault();
        if (route is null || Shown(route))
        {
            return route;
        }

        route = ParentOf.GetValueOrDefault(route, route);

        // Without its own row (Sell with several businesses, All products with one) the screen belongs to a business.
        return Shown(route) ? route : route switch
        {
            Routes.Till => _modules.Store ? Routes.Store : Routes.Gadgets,
            Routes.Products or Routes.Stock when Businesses is [var first, ..] => first.Route,
            _ => route,
        };
    }

    private bool Shown(string route) => Items.Any(i => i.IsVisible && string.Equals(i.Route, route, StringComparison.OrdinalIgnoreCase));

    /// <summary>Screens opened from a menu screen light up that menu item.</summary>
    private static readonly Dictionary<string, string> ParentOf = new(StringComparer.OrdinalIgnoreCase)
    {
        [Routes.ProductEdit] = Routes.Products,
        [Routes.CatalogSetup] = Routes.Products,
        [Routes.CatalogCsv] = Routes.Products,
        [Routes.PriceCheck] = Routes.Products,
        [Routes.StockItem] = Routes.Stock,
        [Routes.StockDocuments] = Routes.Stock,
        [Routes.StockDocument] = Routes.Stock,
        [Routes.StockCount] = Routes.Stock,
        [Routes.OpenSack] = Routes.Stock,
        [Routes.Transfers] = Routes.Stock,
        [Routes.Transfer] = Routes.Stock,
        [Routes.SaleDetails] = Routes.Sales,
        [Routes.SaleReturn] = Routes.Sales,
        [Routes.Customer] = Routes.Customers,
        [Routes.CustomerEdit] = Routes.Customers,
        [Routes.Readings] = Routes.CashDrawer,
        [Routes.Supplier] = Routes.Suppliers,
        [Routes.SupplierEdit] = Routes.Suppliers,
        [Routes.PurchaseOrders] = Routes.Suppliers,
        [Routes.PurchaseOrder] = Routes.Suppliers,
        [Routes.Reports] = Routes.Dashboard,
        [Routes.TodaysMenu] = Routes.Carinderia,
        [Routes.FoodTill] = Routes.Carinderia,
        [Routes.FoodSettings] = Routes.Carinderia,
        [Routes.Serials] = Routes.Gadgets,
        [Routes.Jobs] = Routes.Gadgets,
        [Routes.Job] = Routes.Gadgets,
        [Routes.Quotations] = Routes.Gadgets,
        [Routes.Quotation] = Routes.Gadgets,
        [Routes.Reservations] = Routes.Gadgets,
        [Routes.Reservation] = Routes.Gadgets,
        [Routes.Installments] = Routes.Gadgets,
        [Routes.GadgetSettings] = Routes.Gadgets,
        [Routes.StoreModules] = Routes.Settings,
        [Routes.FastOrder] = Routes.FastFood,
        [Routes.ReadyList] = Routes.FastFood,
        [Routes.FastSetup] = Routes.FastFood,
        [Routes.MenuBoard] = Routes.FastFood,
        [Routes.Meals] = Routes.FastFood,
        [Routes.ItemSizes] = Routes.FastFood,
        [Routes.Recipes] = Routes.FastFood,
        [Routes.RecipeEdit] = Routes.FastFood,
    };

    [RelayCommand]
    private Task GoAsync(NavItem item) => OpenAsync(item.Route, null);

    /// <summary>A new header search box for one screen.</summary>
    public HeaderSearch CreateSearch() => new(_runner, OpenAsync);

    /// <summary>
    /// Opens a screen by route. Menu screens open the way the sidebar opens them (straight on Home); other screens and
    /// record screens (with parameters) are pushed on top of the current one, so Back returns to it.
    /// </summary>
    public async Task OpenAsync(string route, IDictionary<string, object>? parameters)
    {
        var shell = Shell.Current;
        if (shell is null)
        {
            return;
        }

        var location = shell.CurrentState?.Location?.OriginalString ?? string.Empty;
        var path = Segments(location);
        var isLast = path.Length > 0 && string.Equals(path[^1], route, StringComparison.OrdinalIgnoreCase);
        var nav = shell.Navigation;
        var row = Items.FirstOrDefault(i => string.Equals(i.Route, route, StringComparison.OrdinalIgnoreCase));
        if (parameters is null && isLast && (row is null || nav.NavigationStack.Count <= 2))
        {
            return;
        }

        if (route == "home")
        {
            SetActive(route);
            await nav.PopToRootAsync(false);
            return;
        }

        if (parameters is not null || row is null)
        {
            await _navigator.GoToAsync(route, parameters);
            return;
        }

        // Light the menu row at once, before the screen changes.
        _opening = route;
        SetActive(route);
        try
        {
            if (isLast)
            {
                // The same screen, but opened for one business: start again from Home for the whole list.
                await nav.PopToRootAsync(false);
            }

            await OpenRowAsync(shell, nav, row);
        }
        finally
        {
            _opening = null;
        }
    }

    private static async Task OpenRowAsync(Shell shell, INavigation nav, NavItem row)
    {
        // Every menu screen sits directly on Home, so Back always returns to Home. Push the new screen first and then
        // drop the screens between Home and it: going through Home first made Home flash between two screens.
        await shell.GoToAsync(row.Location, false);
        var stack = nav.NavigationStack;
        for (var i = stack.Count - 2; i >= 1; i--)
        {
            if (stack[i] is { } page)
            {
                nav.RemovePage(page);
            }
        }
    }

    /// <summary>The session screens show the lock screen when the session locks.</summary>
    [RelayCommand]
    private Task LockAsync() => _runner.RunAsync((sp, _) => sp.GetRequiredService<SignInHandler>().LockAsync());

    /// <summary>Own PIN or password (needs no permission; the screen checks the current PIN).</summary>
    [RelayCommand]
    private Task ChangeCredentialsAsync() => OpenAsync(Routes.ChangeCredentials, null);

    /// <summary>
    /// Signs out after a confirmation. Uses the same <see cref="SignInHandler.SignOutAsync"/> as "Switch user": it ends
    /// the session and writes the audit entry; the session screens then go to Sign in with a fresh back stack, so Back
    /// cannot return to a signed-in screen.
    /// </summary>
    [RelayCommand]
    private async Task SignOutAsync()
    {
        if (!await _runner.Notifier.ConfirmAsync("Sign out?", "You will need your PIN to sign in again. Held carts stay on this device.",
                "Sign out", "Stay signed in"))
        {
            return;
        }

        var error = await _runner.RunAsync((sp, _) => sp.GetRequiredService<SignInHandler>().SignOutAsync());
        if (error is not null)
        {
            _runner.Notifier.Show(NoticeKind.Error, error, "Could not sign out");
        }
    }
}

/// <summary>One row of the sidebar menu.</summary>
public sealed partial class NavItem(string icon, string title, string route, Func<SessionInfo, bool> visible, string? group = null, string? location = null)
    : ObservableObject
{
    public string? Group { get; } = group;

    /// <summary>What the shell opens: the route, with its query when the screen needs one.</summary>
    public string Location { get; } = location ?? route;

    /// <summary>The group's name, on the first row shown of the group.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHeading))]
    public partial string? Heading { get; set; }

    public bool HasHeading => Heading is not null;

    public string Icon { get; } = icon;

    public string Title { get; } = title;

    public string Route { get; } = route;

    public Func<SessionInfo, bool> Visible { get; } = visible;

    [ObservableProperty]
    public partial bool IsVisible { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }
}

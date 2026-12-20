using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Resources.Styles;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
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
    public const string Maker = "by Fourseventechnology.com";
    public const string Tagline = "Your trusted partner in every sale.";

    private readonly ICurrentSession _session;
    private readonly CommandRunner _runner;
    private readonly INavigator _navigator;
    private IDispatcherTimer? _clock;

    public AppChrome(ICurrentSession session, CommandRunner runner, IAppEnvironment environment, INavigator navigator)
    {
        _session = session;
        _runner = runner;
        _navigator = navigator;
        // Windows reports four parts (0.11.0.0); show the X.Y.Z display version.
        var parts = environment.AppVersion.Split('.');
        Version = $"v{(parts.Length == 4 && parts[3] == "0" ? string.Join('.', parts[..3]) : environment.AppVersion)}";
        Items =
        [
            new NavItem(Icons.Home, "Home", "home", _ => true),
            new NavItem(Icons.PointOfSale, "Sell", Routes.Till, s => s.Has(Permissions.SalesSell)),
            new NavItem(Icons.ReceiptLong, "Sales", Routes.Sales, s => s.Has(Permissions.SalesSell)),
            new NavItem(Icons.CurrencyExchange, "E-wallet & bills", Routes.Services, s => s.Has(Permissions.ServicesSell)),
            new NavItem(Icons.Inventory2, "Products", Routes.Products, _ => true),
            new NavItem(Icons.StackedBarChart, "Stock", Routes.Stock, s => s.Has(Permissions.InventoryView)),
            new NavItem(Icons.Group, "Customers & utang", Routes.Customers, s => s.Has(Permissions.CustomersView)),
            new NavItem(Icons.Payments, "Cash drawer", Routes.CashDrawer, s => s.Has(Permissions.SalesSell)),
            new NavItem(Icons.LocalShipping, "Suppliers", Routes.Suppliers, s => s.Has(Permissions.SuppliersView)),
            new NavItem(Icons.AccountBalanceWallet, "Expenses", Routes.Expenses, s => s.Has(Permissions.ExpensesRecord)),
            new NavItem(Icons.Monitoring, "Reports", Routes.Dashboard, s => s.Has(Permissions.ReportsView)),
            new NavItem(Icons.Settings, "Settings", Routes.Settings, _ => true),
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

    [ObservableProperty]
    public partial string Clock { get; set; } = string.Empty;

    /// <summary>Starts the clock that ticks every 15 seconds (header date and time).</summary>
    public void StartClock(IDispatcher dispatcher)
    {
        if (_clock is not null)
        {
            return;
        }

        _clock = dispatcher.CreateTimer();
        _clock.Interval = TimeSpan.FromSeconds(15);
        _clock.Tick += (_, _) => Tick();
        _clock.Start();
    }

    private void Tick() => Clock = DateTime.Now.ToString("ddd, MMM d · h:mm tt", System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>Re-reads the user, store and which menu items they may see.</summary>
    public async Task RefreshAsync()
    {
        var current = _session.Current;
        UserName = current is null ? string.Empty : current.DisplayName;
        foreach (var item in Items)
        {
            item.IsVisible = current is not null && item.Visible(current);
        }

        if (current is null)
        {
            StoreName = string.Empty;
            return;
        }

        var (summary, _) = await _runner.RunAsync((sp, _) => sp.GetRequiredService<GetCurrentBusinessHandler>().HandleAsync());
        if (summary is not null)
        {
            StoreName = summary.BranchName;
        }
    }

    /// <summary>Marks the menu item of the screen on show (by its route's last segment).</summary>
    public void SetActive(string? route)
    {
        if (route is not null && ParentOf.TryGetValue(route, out var parent))
        {
            route = parent;
        }

        foreach (var item in Items)
        {
            item.IsActive = route is not null && string.Equals(item.Route, route, StringComparison.OrdinalIgnoreCase);
        }
    }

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
        var last = location.TrimEnd('/').Split('/').LastOrDefault() ?? string.Empty;
        if (parameters is null && string.Equals(last, route, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var nav = shell.Navigation;
        if (route == "home")
        {
            SetActive(route);
            await nav.PopToRootAsync(false);
            return;
        }

        if (parameters is not null || !Items.Any(i => string.Equals(i.Route, route, StringComparison.OrdinalIgnoreCase)))
        {
            await _navigator.GoToAsync(route, parameters);
            return;
        }

        // Light the menu row at once, before the screen changes.
        SetActive(route);

        // Every menu screen sits directly on Home, so Back always returns to Home. Push the new screen first and then
        // drop the screens between Home and it: going through Home first made Home flash between two screens.
        await shell.GoToAsync(route, false);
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
}

/// <summary>One row of the sidebar menu.</summary>
public sealed partial class NavItem(string icon, string title, string route, Func<SessionInfo, bool> visible) : ObservableObject
{
    public string Icon { get; } = icon;

    public string Title { get; } = title;

    public string Route { get; } = route;

    public Func<SessionInfo, bool> Visible { get; } = visible;

    [ObservableProperty]
    public partial bool IsVisible { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }
}

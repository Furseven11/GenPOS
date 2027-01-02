using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Resources.Styles;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Navigation;
using UniversalPOS.Application.Organization;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Licensing;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.Services.Ui;

/// <summary>
/// State of the app frame shared by every signed-in screen: the menu (docs/SPRINT-25.md), branch and counter, user, clock and version.
/// One instance for the app (<see cref="Current"/>) so the ControlTemplate can reach it without a page view model.
/// Menu visibility only; every command re-checks its permission in the Application layer.
/// </summary>
public sealed partial class AppChrome : ObservableObject
{
    public const string ProductName = AppEdition.ProductName;

    /// <summary>The logo (Resources/Images/brand_mark.svg; MAUI turns it into a PNG at build).</summary>
    public const string LogoImage = "brand_mark.png";

    public const string Maker = "by Fourseventechnology.com";
    public const string Tagline = "Your trusted partner in every sale.";

    /// <summary>The service this counter sold last (a <see cref="SellChoice.Key"/>), so Sell opens where the cashier left it.</summary>
    private const string LastSellKey = "menu.lastsell";

    private const string ManageGroup = "Manage";
    private const string WholeGroup = "Whole business";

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

    /// <summary>The service whose tools the sidebar shows; one at a time.</summary>
    private string? _openService;

    public AppChrome(ICurrentSession session, CommandRunner runner, IAppEnvironment environment, INavigator navigator,
        UniversalPOS.Application.StoreOrders.StoreOrderSignal storeOrders)
    {
        _session = session;
        _runner = runner;
        _navigator = navigator;
        Version = $"v{environment.DisplayVersion}";

        // The four places (docs/SPRINT-25.md): the bar at the bottom of phones and the Z108. The PC's sidebar starts with the first two.
        var home = new NavItem(Icons.Home, "Home", Home, _ => true);
        var sell = new NavItem(Icons.Sell, "Sell", SellPlace, _ => SellChoices.Count > 0);
        Places =
        [
            home,
            sell,
            new NavItem(Icons.Products, ManageGroup, Routes.Manage, _ => true),
            new NavItem(Icons.Reports, WholeGroup, Routes.Whole, _ => true) { ShortTitle = "Business" },
        ];
        Items =
        [
            home,
            sell,
            .. ServiceMenu.All.SelectMany(ServiceRows),

            // Shared by every service: one set of sales, customers, cash and suppliers.
            // With one service on, its own Sales is all there is.
            Whole(Icons.Receipt, "All sales", "Every service together: reprint, void and return.", Routes.Sales,
                s => s.Has(Permissions.SalesSell) && ServiceMenu.All.Count(m => m.Area is not null && ToolsOf(m, s).Count > 0) != 1),
            Whole(Icons.Customers, "Customers & utang", "Who owes, payments and statements.", Routes.Customers, s => s.Has(Permissions.CustomersView)),
            Whole(Icons.CashDrawer, "Cash drawer", "Shift, cash in and out, X- and Z-readings.", Routes.CashDrawer, s => s.Has(Permissions.SalesSell)),
            Whole(Icons.Suppliers, "Suppliers", "Orders, deliveries and what you owe them.", Routes.Suppliers, s => s.Has(Permissions.SuppliersView)),
            Whole(Icons.Expenses, "Expenses", "Rent, power, wages and other costs.", Routes.Expenses, s => s.Has(Permissions.ExpensesRecord)),
            Whole(Icons.Reports, "All reports", "The whole branch, every service together.", Routes.Dashboard, s => s.Has(Permissions.ReportsView)),
            Whole(Icons.Settings, "App settings", "Users, printer, BIR, backup and cloud.", Routes.Settings, _ => true),
        ];
        Current = this;
        FollowStoreOrders(storeOrders);
        _session.Changed += (_, _) => MainThread.BeginInvokeOnMainThread(() => _ = RefreshAsync());
        Tick();
    }

    private const string Home = "home";

    /// <summary>The Sell place; it opens the till of the service sold last, so it is not a screen by itself.</summary>
    private const string SellPlace = "sell";

    private static readonly string[] SellRoutes = [Routes.Till, Routes.FoodTill, Routes.FastOrder, Routes.Services];

    private static NavItem Whole(string icon, string title, string detail, string route, Func<SessionInfo, bool> visible) =>
        new(icon, title, route, visible) { Group = WholeGroup, Detail = detail };

    /// <summary>A service and, under it, its tools.</summary>
    private IEnumerable<NavItem> ServiceRows(MenuService service)
    {
        yield return new NavItem(IconOf(service), service.Title, service.Key, s => ToolsOf(service, s).Count > 0) { Group = ManageGroup, Service = service };
        foreach (var tool in service.Tools)
        {
            yield return new NavItem(string.Empty, tool.Title, tool.Route,
                s => _openService == service.Key && ToolsOf(service, s).Contains(tool)) { Group = ManageGroup, Service = service, Tool = tool };
        }
    }

    /// <summary>The picture of a module, on the buttons of Manage.</summary>
    public static string IconOf(ServiceTool tool) => tool switch
    {
        ServiceTool.Categories => Icons.Discount,
        ServiceTool.Receive => Icons.Suppliers,
        ServiceTool.Stock => Icons.Stock,
        ServiceTool.Orders => Icons.Bills,
        ServiceTool.Sales => Icons.Receipt,
        ServiceTool.Reports => Icons.Reports,
        ServiceTool.Settings => Icons.Settings,
        _ => Icons.Products,
    };

    /// <summary>The service opened last, so Manage shows it open again.</summary>
    public string? OpenService => _openService;

    public static string IconOf(MenuService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        return service.Area is { } area ? BusinessHub.Of(area).Icon : Icons.EWallet;
    }

    /// <summary>The tools of a service this user may open. A service that was switched off keeps Orders while some are still open.</summary>
    public IReadOnlyList<MenuTool> ToolsOf(MenuService service) => _session.Current is { } current ? ToolsOf(service, current) : [];

    private IReadOnlyList<MenuTool> ToolsOf(MenuService service, SessionInfo user)
    {
        var isOn = service.Area is { } area ? (BusinessAreas.Active(_modules) & area) != 0 : _modules.EServices;
        var left = (service.Area == BusinessArea.Carinderia && _openOrdersLeft) || (service.Area == BusinessArea.Gadgets && _gadgetsLeft);
        if (service.Area == BusinessArea.Store)
        {
            // Only the counter that gets the branch's QR orders has the list (docs/SPRINT-48.md).
            return [.. service.Tools.Where(t => (t.Tool == ServiceTool.Orders ? _storeOrdersOn : isOn) && t.VisibleTo(user.Has))];
        }

        return [.. service.Tools.Where(t => (isOn || (left && t.Tool == ServiceTool.Orders)) && t.VisibleTo(user.Has))];
    }

    /// <summary>The app's frame state; set when the DI container creates it at startup.</summary>
    public static AppChrome? Current { get; private set; }

    public string Name => ProductName;

    public string By => Maker;

    public string Slogan => Tagline;

    public string Version { get; }

    /// <summary>The sidebar of the PC, top to bottom.</summary>
    public IReadOnlyList<NavItem> Items { get; }

    /// <summary>The bar at the bottom of phones and the Z108.</summary>
    public IReadOnlyList<NavItem> Places { get; }

    /// <summary>The rows of Whole business, for its own screen on phones and the Z108.</summary>
    public IEnumerable<NavItem> WholeItems => Items.Where(i => i.Group == WholeGroup && i.IsVisible);

    /// <summary>The services this user can open here, in menu order.</summary>
    public IReadOnlyList<MenuService> Services => [.. ServiceMenu.All.Where(s => ToolsOf(s).Count > 0)];

    /// <summary>The branch this counter belongs to.</summary>
    [ObservableProperty]
    public partial string StoreName { get; set; } = string.Empty;

    /// <summary>"Main branch · Counter 1".</summary>
    [ObservableProperty]
    public partial string PlaceText { get; set; } = Maker;

    /// <summary>The service on sale, on the switch in the top bar of Sell.</summary>
    [ObservableProperty]
    public partial string SellTitle { get; set; } = string.Empty;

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
    /// Set by the sign-in screen, which has already read the user, store and rights: the frame of the first screen need not read them again.
    /// </summary>
    public bool IsFresh { get; set; }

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

    /// <summary>What can be sold on this counter by this user, in menu order.</summary>
    public IReadOnlyList<SellChoice> SellChoices
    {
        get
        {
            List<SellChoice> choices = [];
            if (_session.Current?.Has(Permissions.SalesSell) == true)
            {
                choices.AddRange(Businesses.Select(h => new SellChoice(h.Menu.Key, h.Title, h.SellRoute, h.SellParameters)));
            }

            if (_modules.EServices && _session.Current?.Has(Permissions.ServicesSell) == true)
            {
                choices.Add(new SellChoice(ServiceMenu.EWallet.Key, ServiceMenu.EWallet.Title, Routes.Services, null));
            }

            return choices;
        }
    }

    /// <summary>Shows the menu items of what this store sells (also called after the choice or the food settings are saved).</summary>
    public async Task RefreshModulesAsync()
    {
        var current = _session.Current;
        if (current is null)
        {
            return;
        }

        var (modules, _) = await _runner.ReadAsync(sp => sp.GetRequiredService<UniversalPOS.Application.Licensing.StoreModulesHandler>().ActiveAsync());
        _modules = modules ?? _modules;
        _openOrdersLeft = false;
        if (!_modules.Food && current.Has(Permissions.FoodOrders))
        {
            var (orders, _) = await _runner.ReadAsync(sp => sp.GetRequiredService<UniversalPOS.Application.Food.OpenOrderHandler>().ListAsync());
            _openOrdersLeft = orders is { Count: > 0 };
        }

        _gadgetsLeft = false;
        if (!_modules.Gadgets && current.Has(Permissions.SalesSell))
        {
            var (left, _) = await _runner.ReadAsync<object>(async sp =>
                (await sp.GetRequiredService<UniversalPOS.Application.Gadgets.JobHandler>().ListAsync(take: 1)).Count > 0
                || (await sp.GetRequiredService<UniversalPOS.Application.Gadgets.ReservationHandler>().ListAsync(take: 1)).Count > 0);
            _gadgetsLeft = left is true;
        }

        ShowItems(current);
        await RefreshStoreOrdersAsync();
    }

    /// <summary>Shows the rows this user may open here; the first row of a group carries the group's name.</summary>
    private void ShowItems(SessionInfo? current)
    {
        string? group = null;
        foreach (var item in Items.Union(Places))
        {
            item.IsVisible = current is not null && item.Visible(current);
            item.IsAllowed = current is not null && (item is { Service: { } service, Tool: { } tool } ? ToolsOf(service, current).Contains(tool) : item.IsVisible);
            item.IsOpen = item is { Service: { } own, Tool: null } && own.Key == _openService;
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

        var (loaded, _) = await _runner.ReadAsync(async sp =>
            (await sp.GetRequiredService<GetCurrentBusinessHandler>().HandleAsync(),
             await sp.GetRequiredService<CurrentUserProfileHandler>().GetAsync()));
        await RefreshModulesAsync();
        if (loaded.Item1 is { } summary)
        {
            StoreName = summary.BranchName;
            PlaceText = string.IsNullOrWhiteSpace(summary.CounterName) ? summary.BranchName : $"{summary.BranchName} · {summary.CounterName}";
            UseTimeZone(summary.TimeZone);
        }

        RoleText = loaded.Item2 is { } profile
            ? (profile.RoleText.Length > 0 ? profile.RoleText : current.IsOwner ? "Owner" : string.Empty)
            : string.Empty;
    }

    /// <summary>
    /// Marks the menu items of the screen on show. <paramref name="location"/> is the whole path
    /// ("//home/manage/store-products/productedit"): a screen opened from a tool keeps that tool lit.
    /// </summary>
    public void SetActive(string? location)
    {
        var (place, service, route) = Where(_opening is { } opening ? [opening] : Segments(location));
        if (service is not null && _openService != service.Key)
        {
            _openService = service.Key;
            ShowItems(_session.Current);
        }

        foreach (var item in Items.Union(Places))
        {
            item.IsActive = string.Equals(item.Route, route, StringComparison.OrdinalIgnoreCase) || item.Route == place;
        }
    }

    private static string[] Segments(string? location) =>
        (location ?? string.Empty).Split('?')[0].Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The place, the service and the menu row a path belongs to.</summary>
    private (string Place, MenuService? Service, string? Route) Where(string[] path)
    {
        var last = path.LastOrDefault();
        if (last is null || string.Equals(last, Home, StringComparison.OrdinalIgnoreCase))
        {
            return (Home, null, Home);
        }

        if (last == SellPlace || SellRoutes.Contains(last, StringComparer.OrdinalIgnoreCase))
        {
            return (SellPlace, null, SellPlace);
        }

        // Inside a service: its module that the screen belongs to, else the module it was opened from.
        var from = path.Reverse().Select(ServiceMenu.Find).FirstOrDefault(f => f is not null)?.Service ?? (Services.Where(s => s.Area is not null).ToList() is [var one] ? one : null);
        if (from is not null)
        {
            foreach (var screen in path.Reverse())
            {
                var row = ParentOf.GetValueOrDefault(screen, screen);
                var tool = row switch
                {
                    Routes.Products => from.Tool(ServiceTool.Products),
                    Routes.CatalogSetup => from.Tool(ServiceTool.Categories),
                    Routes.Stock => from.Tool(ServiceTool.Stock),
                    Routes.Sales => from.Tool(ServiceTool.Sales),
                    _ => from.Tools.FirstOrDefault(t => t.Route == row),
                };
                if (tool is not null)
                {
                    return (Routes.Manage, from, tool.Route);
                }

                if (path.Contains(Routes.Whole) || Items.Any(i => i.Group == WholeGroup && i.IsVisible && i.Route == row))
                {
                    break;
                }
            }
        }

        // From the deepest screen up: the first one that is in the menu, or belongs to one that is.
        foreach (var screen in path.Reverse())
        {
            var row = ParentOf.GetValueOrDefault(screen, screen);
            if (ServiceMenu.Find(row) is var (service, _))
            {
                return (Routes.Manage, service, row);
            }

            if (Items.FirstOrDefault(i => i.Group == WholeGroup && i.Route == row) is { } whole)
            {
                return (Routes.Whole, null, whole.Route);
            }

            if (row is Routes.Manage or Routes.Products or Routes.Stock or Routes.CatalogSetup)
            {
                return (Routes.Manage, null, null);
            }
        }

        return (last == Routes.Whole ? Routes.Whole : Home, null, null);
    }

    /// <summary>The words in the top bar for a tool: "Store › Products" beside the sidebar, "Store" above the tabs. Null for other screens.</summary>
    public static string? TitleOf(string? route, bool wide) =>
        ServiceMenu.Find(route) is var (service, tool) ? wide ? $"{service.Title} › {tool.Title}" : service.Title : null;

    /// <summary>The tools of the service this screen belongs to, for the tabs above it; empty when it is not a tool.</summary>
    public IReadOnlyList<NavItem> TabsOf(string? route) =>
        ServiceMenu.Find(route) is var (service, _) ? [.. Items.Where(i => i.Tool is not null && i.Service == service)] : [];

    public static bool IsSell(string? route) => SellRoutes.Contains(route, StringComparer.OrdinalIgnoreCase);

    /// <summary>The tills fill narrow screens: no bar with the four places under them, and Back in the top bar instead (docs/SPRINT-34.md).</summary>
    public static bool IsFullScreen(string? route) => route is Routes.Till or Routes.FoodTill or Routes.FastOrder;

    /// <summary>The menu screen being opened, for a frame that is made before its page is on show.</summary>
    public string? OpeningRoute => _opening;

    /// <summary>Screens opened from a menu screen light up that menu item.</summary>
    private static readonly Dictionary<string, string> ParentOf = new(StringComparer.OrdinalIgnoreCase)
    {
        [Routes.ProductEdit] = Routes.Products,
        [Routes.CatalogCsv] = Routes.Products,
        [Routes.PriceCheck] = Routes.Products,
        [Routes.StockItem] = Routes.Stock,
        [Routes.StockDocuments] = Routes.Stock,
        [Routes.StockDocument] = Routes.Stock,
        [Routes.StockCount] = Routes.Stock,
        [Routes.OpenSack] = Routes.Stock,
        [Routes.Transfers] = Routes.Stock,
        [Routes.Transfer] = Routes.Stock,
        [Routes.ServiceMove] = Routes.Stock,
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
        [Routes.InventoryValue] = Routes.Dashboard,
        [Routes.DeliveryReport] = Routes.Dashboard,
        [Routes.Delivery] = Routes.Dashboard,
        [Routes.TodaysMenu] = "carinderia-products",
        [Routes.FoodSettings] = "carinderia-settings",
        [Routes.StoreOrder] = Routes.StoreOrders,
        [Routes.Serials] = "gadgets-stock",
        [Routes.Jobs] = "gadgets-orders",
        [Routes.Job] = "gadgets-orders",
        [Routes.Quotations] = "gadgets-orders",
        [Routes.Quotation] = "gadgets-orders",
        [Routes.Reservations] = "gadgets-orders",
        [Routes.Reservation] = "gadgets-orders",
        [Routes.Installments] = "gadgets-orders",
        [Routes.GadgetSettings] = "gadgets-settings",
        [Routes.ServiceWallets] = "ewallet-stock",
        [Routes.StoreModules] = Routes.Settings,
        [Routes.Users] = Routes.Settings,
        [Routes.Roles] = Routes.Settings,
        [Routes.PrinterSettings] = Routes.Settings,
        [Routes.BirRegistration] = Routes.Settings,
        [Routes.Records] = Routes.Settings,
        [Routes.Business] = Routes.Settings,
        [Routes.Backup] = Routes.Settings,
        [Routes.CloudAccount] = Routes.Settings,
        [Routes.DeviceTransfer] = Routes.Settings,
        [Routes.Sync] = Routes.Settings,
        [Routes.ReadyList] = "fastfood-orders",
        [Routes.FastSetup] = "fastfood-settings",
        [Routes.MenuBoard] = "fastfood-settings",
        [Routes.Meals] = "fastfood-settings",
        [Routes.ItemSizes] = "fastfood-settings",
        [Routes.Recipes] = "fastfood-settings",
        [Routes.RecipeEdit] = "fastfood-settings",
    };

    [RelayCommand]
    private Task GoAsync(NavItem item) => OpenAsync(item.Route, null);

    /// <summary>A new header search box for one screen.</summary>
    public HeaderSearch CreateSearch() => new(_runner, OpenAsync);

    /// <summary>Set by the till on show: asks about items not yet paid. False = stay on the sale.</summary>
    public Func<Task<bool>>? BeforeLeavingSale { get; set; }

    /// <summary>
    /// Opens a screen by route. Menu screens open the way the menu opens them (straight on Home, or on Manage or Whole business
    /// when they were opened from there); other screens and record screens (with parameters) are pushed on top of the current
    /// one, so Back returns to it.
    /// </summary>
    public async Task OpenAsync(string route, IDictionary<string, object>? parameters)
    {
        if (Shell.Current is not { } shell)
        {
            return;
        }

        if (route == SellPlace || (parameters is null && IsSell(route)))
        {
            await OpenSellAsync(SellChoices.FirstOrDefault(c => c.Route == route)
                                ?? SellChoices.FirstOrDefault(c => c.Key == Preferences.Default.Get(LastSellKey, string.Empty))
                                ?? SellChoices.FirstOrDefault());
            return;
        }

        // A service opens on its first tool; with one service on, Manage is that service.
        var service = ServiceMenu.All.FirstOrDefault(s => s.Key == route) ?? (route == Routes.Manage && Services is [var only] ? only : null);
        if (service is not null)
        {
            if (ToolsOf(service) is not [var first, ..])
            {
                return;
            }

            route = first.Route;
        }

        var nav = shell.Navigation;
        var path = Segments(shell.CurrentState?.Location?.OriginalString);
        var isLast = path.Length > 0 && string.Equals(path[^1], route, StringComparison.OrdinalIgnoreCase);
        var row = Items.Union(Places).FirstOrDefault(i => string.Equals(i.Route, route, StringComparison.OrdinalIgnoreCase));
        if (parameters is null && isLast)
        {
            return;
        }

        if (parameters is not null || row is null)
        {
            await _navigator.GoToAsync(route, parameters);
            return;
        }

        if (!await MayLeaveAsync(nav))
        {
            return;
        }

        if (route == Home)
        {
            SetActive(route);
            await nav.PopToRootAsync(false);
            return;
        }

        await OpenRowAsync(shell, route, row is { Service: { } own, Tool: { } tool } ? ParametersOf(own, tool) : null, under: row switch
        {
            { Tool: not null } => Routes.Manage,
            { Group: WholeGroup } => Routes.Whole,
            _ => null,
        });
    }

    private static Dictionary<string, object> ParametersOf(MenuService service, MenuTool tool) =>
        AreaQuery.With(service.Area, (Routes.ToolParameter, tool.Tool));

    /// <summary>The switch in the top bar of Sell.</summary>
    [RelayCommand]
    private async Task SwitchSellAsync()
    {
        var choices = SellChoices;
        if (await _navigator.ChooseAsync("Sell in", [.. choices.Select(c => c.Title)]) is { } title)
        {
            await OpenSellAsync(choices.First(c => c.Title == title));
        }
    }

    /// <summary>Opens the till of one service and remembers it for the next tap on Sell.</summary>
    public async Task OpenSellAsync(SellChoice? choice)
    {
        if (Shell.Current is not { } shell || choice is null)
        {
            return;
        }

        var path = Segments(shell.CurrentState?.Location?.OriginalString);
        if ((path.Length > 0 && path[^1] == choice.Route && SellTitle == choice.Title) || !await MayLeaveAsync(shell.Navigation))
        {
            return;
        }

        Preferences.Default.Set(LastSellKey, choice.Key);
        SellTitle = choice.Title;
        await OpenRowAsync(shell, choice.Route, choice.Parameters, under: null);
    }

    /// <summary>Back in the top bar: asks first when it would leave a sale with items.</summary>
    public async Task BackAsync()
    {
        if (Shell.Current?.CurrentPage is IGoesBack page && page.GoBack())
        {
            return;
        }

        if (Shell.Current is { } shell && (!IsSell(Routing.GetRoute(shell.CurrentPage)) || await MayLeaveAsync(shell.Navigation)))
        {
            await shell.GoToAsync("..");
        }
    }

    private async Task<bool> MayLeaveAsync(INavigation nav)
    {
        var selling = nav.NavigationStack.Any(p => p is not null && IsSell(Routing.GetRoute(p)));
        if (selling && BeforeLeavingSale is { } ask && !await ask())
        {
            return false;
        }

        BeforeLeavingSale = null;
        return true;
    }

    private async Task OpenRowAsync(Shell shell, string route, IDictionary<string, object>? parameters, string? under)
    {
        // Light the menu row at once, before the screen changes.
        _opening = route;
        SetActive(route);
        try
        {
            // Push the new screen first and then drop the screens below it: going through Home first made Home flash between two screens.
            var nav = shell.Navigation;
            var keep = under is not null && nav.NavigationStack.Count > 1 && nav.NavigationStack[1] is { } first && Routing.GetRoute(first) == under ? 2 : 1;
            await (parameters is null ? shell.GoToAsync(route, false) : shell.GoToAsync(route, false, parameters));
            var stack = nav.NavigationStack;
            for (var i = stack.Count - 2; i >= keep; i--)
            {
                if (stack[i] is { } page)
                {
                    nav.RemovePage(page);
                }
            }
        }
        finally
        {
            _opening = null;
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

/// <summary>A screen with views of its own, such as the sale on the till: Back closes those first.</summary>
public interface IGoesBack
{
    /// <summary>True when it went back within the screen; false when the screen itself should close.</summary>
    bool GoBack();
}

/// <summary>One thing that can be sold on this counter: the till it opens and the words on the switch.</summary>
public sealed record SellChoice(string Key, string Title, string Route, IDictionary<string, object>? Parameters);

/// <summary>One row of the menu: a place, a service, a tool of a service, or a screen of the whole business.</summary>
public sealed partial class NavItem(string icon, string title, string route, Func<SessionInfo, bool> visible) : ObservableObject
{
    public string? Group { get; init; }

    /// <summary>What it is for, on the Whole business screen.</summary>
    public string Detail { get; init; } = string.Empty;

    /// <summary>The service this row opens, or whose tool it is.</summary>
    public MenuService? Service { get; init; }

    /// <summary>Set for a tool; it shows under its service.</summary>
    public MenuTool? Tool { get; init; }

    public bool IsTool => Tool is not null;

    /// <summary>Fewer words for the bar of a narrow screen.</summary>
    public string? ShortTitle { get; init; }

    /// <summary>The words on the tab or the bottom bar of a narrow screen.</summary>
    public string TabText => ShortTitle ?? Tool?.Short ?? Title;

    public bool IsService => Service is not null && Tool is null;

    /// <summary>The group's name, on the first row shown of the group.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHeading))]
    public partial string? Heading { get; set; }

    public bool HasHeading => Heading is not null;

    public string Icon { get; } = icon;

    public string Title { get; } = title;

    /// <summary>What waits there ("2 new"); null for nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MenuText))]
    public partial string? Count { get; set; }

    /// <summary>The words in the sidebar.</summary>
    public string MenuText => Count is null ? Title : $"{Title} · {Count}";

    public string Route { get; } = route;

    public Func<SessionInfo, bool> Visible { get; } = visible;

    /// <summary>Shown in the sidebar now (a tool only while its service is open).</summary>
    [ObservableProperty]
    public partial bool IsVisible { get; set; }

    /// <summary>This user may open it; the tabs above a service's screens show it.</summary>
    [ObservableProperty]
    public partial bool IsAllowed { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; }

    /// <summary>The service's tools are listed below it.</summary>
    [ObservableProperty]
    public partial bool IsOpen { get; set; }
}

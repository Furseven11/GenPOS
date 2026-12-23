using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Resources.Styles;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Licensing;
using UniversalPOS.Domain.Sales;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// The screen of one business (docs/SPRINT-15.md): selling, its products or menu and supplies, its stock, its reports and
/// its settings, so the user never leaves the business to do its work. The shared screens open with <see cref="Area"/>
/// and list only its items. Everything here is read from the device, so it is the same with no internet.
/// </summary>
public sealed partial class BusinessHubViewModel(CommandRunner runner, INavigator navigator, ICurrentSession session) : PageViewModel(runner)
{
    /// <summary>Set once by the page.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Subtitle))]
    public partial BusinessArea Area { get; set; } = BusinessArea.Store;

    [ObservableProperty]
    public partial bool IsOff { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<TileSection> Sections { get; set; } = [];

    public string Title => BusinessAreas.Title(Area);

    public string Subtitle => IsFood
        ? "Orders, menu, supplies, stock, reports and settings, all in one place."
        : "Selling, products, stock, reports and settings, all in one place.";

    private bool IsFood => Area is BusinessArea.Carinderia or BusinessArea.FastFood;

    public async Task LoadAsync()
    {
        var area = Area;
        var seesStock = Can(Permissions.InventoryView);
        var facts = await RunAsync(async (sp, _) =>
        {
            var modules = await sp.GetRequiredService<StoreModulesHandler>().ActiveAsync();
            var isOn = (BusinessAreas.Active(modules) & area) != 0;
            var stock = isOn && seesStock ? await sp.GetRequiredService<InventoryQueries>().ListStockAsync(null, filter: StockFilter.NeedsReorder, area: area) : null;
            var menu = isOn && IsFood ? await sp.GetRequiredService<FoodHandler>().ListMenuAsync(area: area) : [];
            var gadgets = area == BusinessArea.Gadgets
                ? new GadgetWork(await sp.GetRequiredService<JobHandler>().ListAsync(), await sp.GetRequiredService<ReservationHandler>().ListAsync(),
                    (await sp.GetRequiredService<QuotationHandler>().ListAsync(packages: false)).Count)
                : null;
            var carinderia = area == BusinessArea.Carinderia
                ? new CarinderiaWork(await sp.GetRequiredService<FoodHandler>().GetSettingsAsync(),
                    Can(Permissions.FoodOrders) ? await sp.GetRequiredService<OpenOrderHandler>().ListAsync() : [])
                : null;
            return new Facts(modules, isOn, stock, menu, gadgets, carinderia);
        });
        if (facts is null)
        {
            return;
        }

        IsOff = !facts.IsOn;
        Sections = facts.IsOn
            ? TileSection.From(
                ("Sell", SellTiles(facts)),
                (IsFood ? "Menu and supplies" : "Products", IsFood ? MenuTiles(facts) : ProductTiles()),
                ("Stock", seesStock ? StockTiles(facts.Stock) : []),
                ("Reports", ReportTiles()),
                ("Settings", SettingTiles(facts)))
            : TileSection.From(("Still open", SellTiles(facts)));
    }

    private Tile?[] SellTiles(Facts facts)
    {
        var sell = facts.IsOn && Can(Permissions.SalesSell);
        var hub = BusinessHub.Of(Area);
        return Area switch
        {
            BusinessArea.Carinderia =>
            [
                sell ? new Tile(Icons.PointOfSale, hub.SellText, "Dine-in, take-out and delivery, with add-ons and notes.", hub.SellLocation, IsMain: true) : null,
                Can(Permissions.FoodOrders) ? new Tile(Icons.ListAlt, "Open orders", OrdersText(facts.Carinderia?.Orders ?? []), Routes.FoodTill,
                    new Dictionary<string, object> { [Routes.ModeParameter] = Routes.FoodMode, [Routes.PanelParameter] = Routes.OrdersPanel }) : null,
            ],
            BusinessArea.FastFood =>
            [
                sell ? new Tile(Icons.PointOfSale, hub.SellText, "Pay first, with a big order number.", hub.SellLocation, IsMain: true) : null,
                sell ? new Tile(Icons.Notifications, "Ready list", "Orders being made and ready to pick up.", Routes.ReadyList) : null,
            ],
            BusinessArea.Gadgets =>
            [
                sell ? new Tile(Icons.PointOfSale, hub.SellText, "Units, parts and accessories, with serial numbers.", hub.SellLocation, IsMain: true) : null,
                .. Can(Permissions.SalesSell) ? GadgetTiles(facts.Gadgets!) : [],
            ],
            _ =>
            [
                sell ? new Tile(Icons.PointOfSale, hub.SellText, "Scan or tap items, by piece, kilo or sack.", hub.SellLocation, IsMain: true) : null,
                new Tile(Icons.BarcodeScanner, "Price check", "Scan an item to see its price and stock.", Routes.PriceCheck),
            ],
        };
    }

    private Tile?[] GadgetTiles(GadgetWork open)
    {
        var late = open.Jobs.Count(j => j.Late);
        var overdue = open.Reservations.Count(r => r.Overdue);
        return
        [
            new Tile(Icons.BarcodeScanner, "Serial numbers", "Look up a unit: supplier, sale, warranty and claims.", Routes.Serials),
            new Tile(Icons.VerifiedUser, "Claims and repairs", open.Jobs.Count == 0 ? "Warranty claims and paid repairs."
                : $"{open.Jobs.Count} open" + (late > 0 ? $" · {late} past 30 days" : string.Empty), Routes.Jobs),
            new Tile(Icons.Description, "Quotations and PC builds", open.Quotations == 0 ? "PC builds by part, packages and printed quotations."
                : $"{open.Quotations} open", Routes.Quotations),
            new Tile(Icons.CalendarMonth, "Reservations and pre-orders", open.Reservations.Count == 0 ? "Deposits and items set aside."
                : $"{open.Reservations.Count} open · deposits {Numbers.Money(open.Reservations.Sum(r => r.Balance))}"
                  + (overdue > 0 ? $" · {overdue} past the pick-up day" : string.Empty), Routes.Reservations),
            Can(Permissions.InstallmentsManage)
                ? new Tile(Icons.AccountBalance, "Installments", "What banks and lenders still owe the store.", Routes.Installments) : null,
        ];
    }

    private Tile?[] ProductTiles()
    {
        var manage = Can(Permissions.CatalogManage);
        return
        [
            new Tile(Icons.Inventory2, "Products and prices", "Find, edit and update what this business sells.", Routes.Products, InArea()),
            manage ? new Tile(Icons.AddBox, "Add a product", "A new item with its barcode and price.", Routes.ProductEdit, InArea((Routes.TypeParameter, ProductType.Stock))) : null,
            BringInTile(manage),
        ];
    }

    private Tile?[] MenuTiles(Facts facts)
    {
        var manage = Can(Permissions.CatalogManage);
        var soldOut = facts.Menu.Count(m => !m.Available);
        return
        [
            new Tile(Icons.RestaurantMenu, "Menu items and prices", facts.Menu.Count == 0 ? "No menu items yet."
                : $"{facts.Menu.Count} on the menu. Edit names, prices and photos.", Routes.Products, InArea((Routes.KindParameter, ProductKind.MenuItems))),
            manage ? new Tile(Icons.AddBox, "Add a menu item", "A dish or drink you sell.", Routes.ProductEdit, InArea((Routes.TypeParameter, ProductType.Menu))) : null,
            new Tile(Icons.Inventory2, "Supplies", "Ingredients, packaging and goods this business uses.", Routes.Products, InArea((Routes.KindParameter, ProductKind.Goods))),
            manage ? new Tile(Icons.AddBox, "Add a supply", "Rice, meat, oil, cups: anything you buy and count.", Routes.ProductEdit, InArea((Routes.TypeParameter, ProductType.Stock))) : null,
            Can(Permissions.FoodMenuAvailability) ? new Tile(Icons.MenuBook, "Today's menu", soldOut == 0 ? "Mark a dish sold out or available."
                : $"{soldOut} sold out today.", Routes.TodaysMenu, InArea()) : null,
            BringInTile(manage),
        ];
    }

    /// <summary>Only a store with another business has products to bring in.</summary>
    private Tile? BringInTile(bool manage) => manage && AppChrome.Current?.Businesses.Count > 1
        ? new Tile(Icons.Add, "Use a product you already have", $"Show an item of another business in {Title} too.", Routes.Products,
            InArea((Routes.ModeParameter, Routes.PickMode)))
        : null;

    private Tile?[] StockTiles(StockListResult? stock)
    {
        var receive = Can(Permissions.InventoryReceive);
        var adjust = Can(Permissions.InventoryAdjust);
        var count = Can(Permissions.InventoryCount);
        var alerts = stock is null || stock.LowCount + stock.OutCount == 0 ? "Nothing is low."
            : string.Join(" · ", new[] { stock.LowCount > 0 ? $"{stock.LowCount} low" : null, stock.OutCount > 0 ? $"{stock.OutCount} out of stock" : null }.OfType<string>());
        return
        [
            receive ? new Tile(Icons.LocalShipping, "Receive stock", "Add a delivery or what you bought.", Routes.StockDocument,
                InArea((Routes.TypeParameter, StockDocumentType.Delivery))) : null,
            new Tile(Icons.StackedBarChart, "Stock on hand", alerts, Routes.Stock, InArea()),
            adjust ? new Tile(Icons.Tune, "Adjust stock", "Spoiled, damaged, used or found items.", Routes.StockDocument,
                InArea((Routes.TypeParameter, StockDocumentType.Adjustment))) : null,
            receive || adjust || count ? new Tile(Icons.History, "Count and history", "Count what is on the shelf, and see past deliveries and adjustments.",
                Routes.StockDocuments, InArea()) : null,
            adjust && Area == BusinessArea.Store ? new Tile(Icons.Inventory, "Open sack or repack", "Turn a sack into kilos or small packs.", Routes.OpenSack) : null,
        ];
    }

    private Tile?[] ReportTiles() =>
    [
        Can(Permissions.ReportsView) ? new Tile(Icons.Monitoring, $"{Title} reports", IsFood ? "Dishes sold, orders, stock used and purchases." : "Sales, stock and purchases.",
            Routes.Reports, InArea()) : null,
    ];

    private Tile?[] SettingTiles(Facts facts)
    {
        var catalog = Can(Permissions.CatalogManage) ? new Tile(Icons.Category, "Categories, brands and units", "The lists used when adding a product.", Routes.CatalogSetup) : null;
        var food = Can(Permissions.FoodSettingsEdit);
        var recipes = facts.Modules.Recipes && Can(Permissions.CatalogManage) ? new Tile(Icons.Blender, "Recipes", "What each menu item uses, so stock goes down as you sell.", Routes.Recipes) : null;
        return Area switch
        {
            BusinessArea.Carinderia =>
            [
                food ? new Tile(Icons.Settings, "Carinderia settings", CarinderiaText(facts.Carinderia?.Settings), Routes.FoodSettings) : null,
                recipes,
                catalog,
            ],
            BusinessArea.FastFood =>
            [
                food ? new Tile(Icons.Settings, "Set up step by step", "Kitchen tickets, late orders, order letter and every step below.", Routes.FastSetup) : null,
                food ? new Tile(Icons.GridView, "Menu board", "Arrange the order screen.", Routes.MenuBoard) : null,
                food || Can(Permissions.PricesManage) ? new Tile(Icons.FormatSize, "Sizes", "Small, medium and large prices.", Routes.ItemSizes) : null,
                food ? new Tile(Icons.Fastfood, "Meals", "Combos with a drink and a side.", Routes.Meals) : null,
                food ? new Tile(Icons.Tune, "Add-ons and changes", "Extra rice, less ice, no onions.", Routes.FoodSettings) : null,
                recipes,
                catalog,
            ],
            BusinessArea.Gadgets =>
            [
                Can(Permissions.BusinessEdit) ? new Tile(Icons.Settings, "Computers & gadgets settings", "Lenders, PC parts, days, the deposit rule and salespeople.", Routes.GadgetSettings) : null,
                catalog,
            ],
            _ =>
            [
                catalog,
                Can(Permissions.CatalogManage) ? new Tile(Icons.Description, "Import or export products", "Add many products at once from a file.", Routes.CatalogCsv) : null,
            ],
        };
    }

    private static string OrdersText(IReadOnlyList<OpenOrderRow> orders) => orders.Count == 0
        ? "No open orders on this device."
        : $"{orders.Count} open order{(orders.Count == 1 ? string.Empty : "s")} · {Numbers.Money(orders.Sum(o => o.Total ?? 0))}";

    private static string CarinderiaText(UniversalPOS.Domain.Food.FoodSettings? s)
    {
        if (s is null)
        {
            return "Order types, kitchen tickets, service charge and add-ons.";
        }

        var channels = s.ChannelList.Count(c => c.Active);
        return string.Join(" · ",
            s.DefaultOrderType == OrderType.TakeOut ? "New sales: take-out" : "New sales: dine-in",
            s.KitchenTickets ? "kitchen tickets on" : "kitchen tickets off",
            s.ServiceChargeOn ? $"service charge {s.ServiceChargePercent.ToString("0.##", CultureInfo.CurrentCulture)}%" : "no service charge",
            channels == 0 ? "no delivery channels" : $"{channels} delivery channel{(channels == 1 ? string.Empty : "s")}");
    }

    /// <summary>Tiles only; every command checks the permission again in the Application layer.</summary>
    private bool Can(string permission) => session.Current?.Has(permission) == true;

    private Dictionary<string, object> InArea(params (string Key, object Value)[] more)
    {
        var parameters = new Dictionary<string, object> { [Routes.AreaParameter] = Area };
        foreach (var (key, value) in more)
        {
            parameters[key] = value;
        }

        return parameters;
    }

    [RelayCommand]
    private Task OpenAsync(Tile tile) => navigator.GoToAsync(tile.Route, tile.Parameters);

    [RelayCommand]
    private Task ModulesAsync() => navigator.GoToAsync(Routes.StoreModules);

    private sealed record GadgetWork(IReadOnlyList<JobRow> Jobs, IReadOnlyList<ReservationRow> Reservations, int Quotations);

    private sealed record CarinderiaWork(UniversalPOS.Domain.Food.FoodSettings Settings, IReadOnlyList<OpenOrderRow> Orders);

    private sealed record Facts(ActiveModules Modules, bool IsOn, StockListResult? Stock, IReadOnlyList<MenuItemRow> Menu, GadgetWork? Gadgets,
        CarinderiaWork? Carinderia);
}

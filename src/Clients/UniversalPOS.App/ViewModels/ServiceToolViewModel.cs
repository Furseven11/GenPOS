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
using UniversalPOS.Application.Licensing;
using UniversalPOS.Application.Navigation;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Licensing;
using UniversalPOS.Domain.Sales;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// The Orders and the Settings tool of a service (docs/SPRINT-25.md): what is still open, or everything that can be set up for
/// it. Products, Stock and Reports have screens of their own. Read from the device, so it is the same with no internet.
/// </summary>
public sealed partial class ServiceToolViewModel(CommandRunner runner, INavigator navigator, ICurrentSession session) : PageViewModel(runner)
{
    public BusinessArea Area { get; set; } = BusinessArea.Store;

    public ServiceTool Tool { get; set; } = ServiceTool.Settings;

    [ObservableProperty]
    public partial bool IsOff { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<TileSection> Sections { get; set; } = [];

    public string Title => BusinessAreas.Title(Area);

    public async Task LoadAsync()
    {
        var (area, orders) = (Area, Tool == ServiceTool.Orders);
        var facts = await RunAsync(async (sp, _) =>
        {
            var modules = await sp.GetRequiredService<StoreModulesHandler>().ActiveAsync();
            var gadgets = orders && area == BusinessArea.Gadgets
                ? new GadgetWork(await sp.GetRequiredService<JobHandler>().ListAsync(), await sp.GetRequiredService<ReservationHandler>().ListAsync(),
                    (await sp.GetRequiredService<QuotationHandler>().ListAsync(packages: false)).Count)
                : null;
            var open = orders && area == BusinessArea.Carinderia && Can(Permissions.FoodOrders)
                ? await sp.GetRequiredService<OpenOrderHandler>().ListAsync() : [];
            var food = !orders && area == BusinessArea.Carinderia ? await sp.GetRequiredService<FoodHandler>().GetSettingsAsync() : null;
            return new Facts(modules, (BusinessAreas.Active(modules) & area) != 0, gadgets, open, food);
        });
        if (facts is null)
        {
            return;
        }

        IsOff = !facts.IsOn;
        Sections = !orders ? TileSection.From(($"{Title} settings", SettingTiles(facts)))
            : area == BusinessArea.Gadgets ? TileSection.From(("Orders and repairs", GadgetTiles(facts.Gadgets!)))
            : TileSection.From(("Open orders", OrderTiles(facts)));
    }

    private Tile?[] OrderTiles(Facts facts)
    {
        var panel = new Dictionary<string, object> { [Routes.ModeParameter] = Routes.FoodMode, [Routes.PanelParameter] = Routes.OrdersPanel };
        return
        [
            facts.IsOn && Can(Permissions.SalesSell)
                ? new Tile(Icons.Sell, "Take a new order", "Dine-in, take-out and delivery, with add-ons and notes.", Routes.FoodTill,
                    BusinessHub.Carinderia.SellParameters, IsMain: true) : null,
            .. facts.Orders.Select(o => new Tile(Icons.Receipt, o.Label, OrderText(o), Routes.FoodTill, panel)),
            Can(Permissions.FoodOrders) && facts.Orders.Count == 0
                ? new Tile(Icons.Receipt, "No open orders", "Orders you save without payment are listed here.", Routes.FoodTill, panel) : null,
        ];
    }

    private static string OrderText(OpenOrderRow o) => string.Join(" · ", new[]
    {
        o.OrderType switch { OrderType.TakeOut => "Take-out", OrderType.Delivery => "Delivery", _ => "Dine-in" },
        $"{o.ItemCount} item{(o.ItemCount == 1 ? string.Empty : "s")}",
        o.Total is { } total ? Numbers.Money(total) : null,
        $"since {o.OpenedAt.ToLocalTime():h:mm tt}",
        o.UnsentCount > 0 ? $"{o.UnsentCount} not sent to the kitchen" : null,
    }.OfType<string>());

    private Tile?[] GadgetTiles(GadgetWork open)
    {
        var late = open.Jobs.Count(j => j.Late);
        var overdue = open.Reservations.Count(r => r.Overdue);
        var sells = Can(Permissions.SalesSell);
        return
        [
            sells ? new Tile(Icons.Approve, "Claims and repairs", open.Jobs.Count == 0 ? "Warranty claims and paid repairs."
                : $"{open.Jobs.Count} open" + (late > 0 ? $" · {late} past 30 days" : string.Empty), Routes.Jobs) : null,
            sells ? new Tile(Icons.Receipt, "Quotations and PC builds", open.Quotations == 0 ? "PC builds by part, packages and printed quotations."
                : $"{open.Quotations} open", Routes.Quotations) : null,
            sells ? new Tile(Symbols.CalendarMonth, "Reservations and pre-orders", open.Reservations.Count == 0 ? "Deposits and items set aside."
                : $"{open.Reservations.Count} open · deposits {Numbers.Money(open.Reservations.Sum(r => r.Balance))}"
                  + (overdue > 0 ? $" · {overdue} past the pick-up day" : string.Empty), Routes.Reservations) : null,
            Can(Permissions.InstallmentsManage)
                ? new Tile(Icons.Utang, "Installments", "What banks and lenders still owe you.", Routes.Installments) : null,
        ];
    }

    private Tile?[] SettingTiles(Facts facts)
    {
        var manage = Can(Permissions.CatalogManage);
        var food = Can(Permissions.FoodSettingsEdit);
        var recipes = facts.Modules.Recipes && manage
            ? new Tile(Icons.Carinderia, "Recipes", "What each menu item uses, so stock goes down as you sell.", Routes.Recipes) : null;
        Tile?[] own = Area switch
        {
            BusinessArea.Carinderia =>
            [
                food ? new Tile(Icons.Settings, "Orders, kitchen and add-ons", CarinderiaText(facts.Food), Routes.FoodSettings) : null,
                recipes,
            ],
            BusinessArea.FastFood =>
            [
                food ? new Tile(Icons.Settings, "Set up step by step", "Kitchen tickets, late orders, order letter and every step below.", Routes.FastSetup) : null,
                food ? new Tile(Icons.Edit, "Menu board", "Arrange the order screen.", Routes.MenuBoard) : null,
                food || Can(Permissions.PricesManage) ? new Tile(Icons.Drinks, "Sizes", "Small, medium and large prices.", Routes.ItemSizes) : null,
                food ? new Tile(Icons.Add, "Add-ons and changes", "Extra rice, less ice, no onions.", Routes.FoodSettings) : null,
                recipes,
            ],
            BusinessArea.Gadgets =>
            [
                Can(Permissions.BusinessEdit) ? new Tile(Icons.Settings, "Lenders, PC parts and salespeople", "Also warranty days and the deposit rule.", Routes.GadgetSettings) : null,
            ],
            _ => [],
        };

        return
        [
            .. own,
            manage ? new Tile(Icons.Products, "Categories, brands and units", "The lists used when adding a product. Shared by every service.", Routes.CatalogSetup) : null,
            manage && AppChrome.Current?.Businesses.Count > 1
                ? new Tile(Icons.Add, "Use an item from another service", $"Show it in {Title} too, with the same stock.", Routes.Products,
                    AreaQuery.With(Area, (Routes.ModeParameter, Routes.PickMode))) : null,
            manage ? new Tile(Icons.Backup, "Import or export products", "Add or change many products at once from a file.", Routes.CatalogCsv) : null,
        ];
    }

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

    [RelayCommand]
    private Task OpenAsync(Tile tile) => navigator.GoToAsync(tile.Route, tile.Parameters);

    [RelayCommand]
    private Task ModulesAsync() => navigator.GoToAsync(Routes.StoreModules);

    private sealed record GadgetWork(IReadOnlyList<JobRow> Jobs, IReadOnlyList<ReservationRow> Reservations, int Quotations);

    private sealed record Facts(ActiveModules Modules, bool IsOn, GadgetWork? Gadgets, IReadOnlyList<OpenOrderRow> Orders,
        UniversalPOS.Domain.Food.FoodSettings? Food);
}

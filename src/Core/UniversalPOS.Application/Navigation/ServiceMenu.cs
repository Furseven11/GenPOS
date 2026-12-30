using UniversalPOS.Application.Catalog;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Navigation;

/// <summary>The modules of a service, always in this order (docs/SPRINT-25.md, all of them since docs/SPRINT-39.md).</summary>
public enum ServiceTool
{
    Products = 1,
    Categories = 2,
    Receive = 3,
    Stock = 4,
    Orders = 5,
    Sales = 6,
    Reports = 7,
    Settings = 8,
}

/// <param name="Route">The screen key the app opens, e.g. "store-products"; it says both the service and the tool.</param>
/// <param name="AnyOf">Any one of these permissions shows it; empty = everyone signed in. Every screen checks again.</param>
public sealed record MenuTool(ServiceTool Tool, string Title, string Route, IReadOnlyList<string> AnyOf)
{
    /// <summary>For the tabs and buttons of narrow screens.</summary>
    public string Short => Tool switch
    {
        ServiceTool.Receive => "Receive",
        ServiceTool.Orders => "Orders",
        _ => Title,
    };

    public bool VisibleTo(Func<string, bool> has)
    {
        ArgumentNullException.ThrowIfNull(has);
        return AnyOf.Count == 0 || AnyOf.Any(has);
    }
}

/// <summary>One service under Manage. <paramref name="Area"/> is null for E-wallet &amp; bills, which sells no products.</summary>
public sealed record MenuService(string Key, string Title, BusinessArea? Area, IReadOnlyList<MenuTool> Tools)
{
    public MenuTool? Tool(ServiceTool tool) => Tools.FirstOrDefault(t => t.Tool == tool);
}

/// <summary>
/// The menu under Manage: every service with the same tools in the same order, so someone who knows the Store also knows
/// the Carinderia. The app and the header search both read this list, so they can't disagree.
/// </summary>
public static class ServiceMenu
{
    public static MenuService Store { get; } = Service("store", BusinessArea.Store, null);

    public static MenuService Carinderia { get; } = Service("carinderia", BusinessArea.Carinderia, "Orders", Permissions.FoodOrders, Permissions.SalesSell);

    public static MenuService FastFood { get; } = Service("fastfood", BusinessArea.FastFood, "Orders", Permissions.SalesSell);

    public static MenuService Gadgets { get; } = Service("gadgets", BusinessArea.Gadgets, "Orders & repairs", Permissions.SalesSell, Permissions.InstallmentsManage);

    public static MenuService EWallet { get; } = new("ewallet", "E-wallet & bills", null,
    [
        new(ServiceTool.Products, "Services", "ewallet-products", [Permissions.ServicesSell]),
        new(ServiceTool.Stock, "Wallets", "ewallet-stock", [Permissions.ServicesSell, Permissions.ServicesManage]),
        new(ServiceTool.Reports, "Reports", "ewallet-reports", [Permissions.ReportsView]),
        new(ServiceTool.Settings, "Settings", "ewallet-settings", [Permissions.ServicesManage]),
    ]);

    /// <summary>In menu order.</summary>
    public static IReadOnlyList<MenuService> All { get; } = [Store, Carinderia, FastFood, Gadgets, EWallet];

    public static MenuService Of(BusinessArea area) => All.First(s => s.Area == area);

    /// <summary>The service and tool of a screen key, or null for a screen that belongs to no service.</summary>
    public static (MenuService Service, MenuTool Tool)? Find(string? route)
    {
        foreach (var service in All)
        {
            if (service.Tools.FirstOrDefault(t => string.Equals(t.Route, route, StringComparison.OrdinalIgnoreCase)) is { } tool)
            {
                return (service, tool);
            }
        }

        return null;
    }

    /// <summary>An example that fits the service, for the empty name box ("e.g. Bicol Express").</summary>
    public static string Example(BusinessArea? area, bool menuItem) => (area, menuItem) switch
    {
        (BusinessArea.Carinderia, true) => "e.g. Bicol Express",
        (BusinessArea.Carinderia, false) => "e.g. Soy Sauce 1L",
        (BusinessArea.FastFood, true) => "e.g. Chicken Sandwich",
        (BusinessArea.FastFood, false) => "e.g. Paper Cups 16oz",
        (BusinessArea.Gadgets, _) => "e.g. Kingston Fury 16GB DDR5",
        (BusinessArea.Store, _) => "e.g. Lucky Me Pancit Canton 60g",
        (_, true) => "e.g. Chicken Adobo",
        _ => "e.g. Bear Brand 33g",
    };

    private static MenuService Service(string key, BusinessArea area, string? orders, params string[] ordersPermissions)
    {
        List<MenuTool> tools =
        [
            new(ServiceTool.Products, "Products", $"{key}-products", []),
            new(ServiceTool.Categories, "Categories", $"{key}-categories", [Permissions.CatalogManage]),
            new(ServiceTool.Receive, "Receive delivery", $"{key}-receive", [Permissions.InventoryReceive]),
            new(ServiceTool.Stock, "Stock", $"{key}-stock", [Permissions.InventoryView]),
        ];
        if (orders is not null)
        {
            tools.Add(new(ServiceTool.Orders, orders, $"{key}-orders", ordersPermissions));
        }

        tools.Add(new(ServiceTool.Sales, "Sales", $"{key}-sales", [Permissions.SalesSell]));
        tools.Add(new(ServiceTool.Reports, "Reports", $"{key}-reports", [Permissions.ReportsView]));
        tools.Add(new(ServiceTool.Settings, "Settings", $"{key}-settings", SettingsPermissions(area)));
        return new MenuService(key, BusinessAreas.Title(area), area, tools);
    }

    private static string[] SettingsPermissions(BusinessArea area) => area switch
    {
        BusinessArea.Carinderia => [Permissions.FoodSettingsEdit, Permissions.CatalogManage],
        BusinessArea.FastFood => [Permissions.FoodSettingsEdit, Permissions.PricesManage, Permissions.CatalogManage],
        BusinessArea.Gadgets => [Permissions.BusinessEdit, Permissions.CatalogManage],
        _ => [Permissions.CatalogManage],
    };
}

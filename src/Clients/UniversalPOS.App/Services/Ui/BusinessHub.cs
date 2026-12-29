using UniversalPOS.App.Resources.Styles;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Navigation;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.App.Services.Ui;

/// <summary>One service the app runs (Store, Carinderia and so on): how it sells and where its products are.</summary>
/// <param name="SellRoute">The screen that sells it, with <paramref name="Mode"/> when the till needs one.</param>
/// <param name="SellText">The words on its Sell button.</param>
public sealed record BusinessHub(BusinessArea Area, string Icon, string SellRoute, string SellText, string? Mode = null)
{
    public static readonly BusinessHub Store = new(BusinessArea.Store, Icons.Sell, Routes.Till, "Sell");

    public static readonly BusinessHub Carinderia = new(BusinessArea.Carinderia, Icons.Carinderia, Routes.FoodTill, "Take orders", Routes.FoodMode);

    public static readonly BusinessHub FastFood = new(BusinessArea.FastFood, Icons.Drinks, Routes.FastOrder, "Take orders");

    public static readonly BusinessHub Gadgets = new(BusinessArea.Gadgets, Symbols.Smartphone, Routes.Till, "Sell");

    /// <summary>In menu order.</summary>
    public static readonly IReadOnlyList<BusinessHub> All = [Store, Carinderia, FastFood, Gadgets];

    public string Title => BusinessAreas.Title(Area);

    public MenuService Menu => ServiceMenu.Of(Area);

    /// <summary>The first tool of the service, where a tap on its name goes.</summary>
    public string Route => Menu.Tools[0].Route;

    /// <summary>What the till needs to know: the service it sells, and the food mode of the Carinderia till.</summary>
    public Dictionary<string, object> SellParameters => Mode is { } mode
        ? AreaQuery.With(Area, (Routes.ModeParameter, mode))
        : AreaQuery.With(Area);

    public static BusinessHub Of(BusinessArea area) => All.First(h => h.Area == area);
}

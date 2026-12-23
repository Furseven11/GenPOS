using UniversalPOS.App.Resources.Styles;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.App.Services.Ui;

/// <summary>One kind of business the app runs, with the screen that holds everything of it (docs/SPRINT-15.md).</summary>
/// <param name="SellLocation">What the shell opens to sell, with its query when the till needs one.</param>
/// <param name="SellText">The words on its Sell button.</param>
public sealed record BusinessHub(BusinessArea Area, string Icon, string Route, string SellLocation, string SellText)
{
    public static readonly BusinessHub Store = new(BusinessArea.Store, Icons.Storefront, Routes.Store, Routes.Till, "Sell");

    public static readonly BusinessHub Carinderia = new(BusinessArea.Carinderia, Icons.Restaurant, Routes.Carinderia,
        $"{Routes.FoodTill}?{Routes.ModeParameter}={Routes.FoodMode}", "Take orders");

    public static readonly BusinessHub FastFood = new(BusinessArea.FastFood, Icons.LunchDining, Routes.FastFood, Routes.FastOrder, "Take orders");

    public static readonly BusinessHub Gadgets = new(BusinessArea.Gadgets, Icons.Smartphone, Routes.Gadgets, Routes.Till, "Sell");

    /// <summary>In menu order.</summary>
    public static readonly IReadOnlyList<BusinessHub> All = [Store, Carinderia, FastFood, Gadgets];

    public string Title => BusinessAreas.Title(Area);

    public static BusinessHub Of(BusinessArea area) => All.First(h => h.Area == area);
}

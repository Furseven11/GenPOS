using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Food;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// The Carinderia menu item: every food service screen in one place (taking orders, open orders, today's menu, food
/// reports and the food settings), so a store that sells food finds them together and a store that doesn't never sees them.
/// </summary>
public sealed partial class CarinderiaViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FoodOff))]
    public partial bool FoodEnabled { get; set; }

    public bool FoodOff => !FoodEnabled;

    [ObservableProperty]
    public partial string OrdersText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string MenuText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SetupText { get; set; } = string.Empty;

    public async Task LoadAsync()
    {
        var loaded = await RunAsync(async (sp, _) =>
        {
            var food = sp.GetRequiredService<FoodHandler>();
            var modules = await sp.GetRequiredService<UniversalPOS.Application.Licensing.StoreModulesHandler>().ActiveAsync();
            var settings = await food.GetSettingsAsync() with { Enabled = modules.Food };
            if (!settings.Enabled)
            {
                return (settings, (IReadOnlyList<OpenOrderRow>)[], (IReadOnlyList<MenuItemRow>)[]);
            }

            return (settings, await sp.GetRequiredService<OpenOrderHandler>().ListAsync(), await food.ListMenuAsync());
        });
        if (loaded.settings is null)
        {
            return;
        }

        var (s, orders, menu) = loaded;
        FoodEnabled = s.Enabled;
        var culture = CultureInfo.CurrentCulture;
        OrdersText = orders.Count == 0
            ? "No open orders on this device."
            : $"{orders.Count} open order{(orders.Count == 1 ? string.Empty : "s")} · {Numbers.Money(orders.Sum(o => o.Total ?? 0))}";
        var soldOut = menu.Count(m => !m.Available);
        MenuText = menu.Count == 0
            ? "No menu items yet: add products of type \"Menu item\"."
            : $"{menu.Count} dishes · {(soldOut == 0 ? "all available" : $"{soldOut} sold out")}";
        var parts = new List<string> { s.DefaultOrderType == OrderType.TakeOut ? "New sales: take-out" : "New sales: dine-in" };
        parts.Add(s.KitchenTickets ? "kitchen tickets on" : "kitchen tickets off");
        parts.Add(s.ServiceChargeOn ? $"service charge {s.ServiceChargePercent.ToString("0.##", culture)}%" : "no service charge");
        var channels = s.ChannelList.Count(c => c.Active);
        parts.Add(channels == 0 ? "no delivery channels" : $"{channels} delivery channel{(channels == 1 ? string.Empty : "s")}");
        SetupText = string.Join(" · ", parts);
    }

    [RelayCommand]
    private Task SellAsync() => navigator.GoToAsync(Routes.FoodTill, new Dictionary<string, object> { [Routes.ModeParameter] = Routes.FoodMode });

    [RelayCommand]
    private Task OrdersAsync() => navigator.GoToAsync(Routes.FoodTill,
        new Dictionary<string, object> { [Routes.ModeParameter] = Routes.FoodMode, [Routes.PanelParameter] = Routes.OrdersPanel });

    [RelayCommand]
    private Task TodaysMenuAsync() => navigator.GoToAsync(Routes.TodaysMenu);

    [RelayCommand]
    private Task ReportsAsync() => navigator.GoToAsync(Routes.Reports, new Dictionary<string, object> { [Routes.TypeParameter] = ReportsViewModel.FoodMode });

    [RelayCommand]
    private Task ModulesAsync() => navigator.GoToAsync(Routes.StoreModules);

    [RelayCommand]
    private Task SettingsAsync() => navigator.GoToAsync(Routes.FoodSettings);

    [RelayCommand]
    private Task MenuItemsAsync() => navigator.GoToAsync(Routes.Products);
}

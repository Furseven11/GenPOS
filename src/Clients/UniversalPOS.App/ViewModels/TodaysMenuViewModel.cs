using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Food;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.App.ViewModels;

/// <summary>One menu item with its available / sold-out switch.</summary>
public sealed partial class MenuItemToggle(MenuItemRow row) : ObservableObject
{
    public MenuItemRow Row { get; } = row;

    public string Title => Row.Name;

    public string Detail => $"{Row.CategoryName ?? "No category"} · {(Row.Price is { } p ? Numbers.Money(p) : "no price")} / {Row.UnitCode}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial bool Available { get; set; } = row.Available;

    public string StatusText => Available ? "Available" : "SOLD OUT";

    /// <summary>Set while the switch is being put back after a refused change, so it does not save again.</summary>
    internal bool Quiet { get; set; }
}

/// <summary>
/// Today's menu (Sprint 08e): the owner adds the menu once as products of type "Menu item" and ticks each dish
/// available or sold out here. Sold-out dishes leave the Menu chip on Sell and can't be added to a sale.
/// </summary>
public sealed partial class TodaysMenuViewModel(CommandRunner runner, INavigator navigator) : PageViewModel(runner)
{
    public ObservableCollection<MenuItemToggle> Items { get; } = [];

    public CategoryFilter Categories => field ??= new(LoadAsync);

    /// <summary>The business this screen was opened for; null lists the whole store.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading))]
    public partial BusinessArea? Area { get; set; }

    public string Heading => AreaQuery.Heading(Area, "Today's menu");

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SummaryText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var (text, area) = (SearchText, Area);
        var rows = await RunAsync((sp, _) => sp.GetRequiredService<FoodHandler>().ListMenuAsync(text, area: area));
        if (rows is null)
        {
            return;
        }

        await Categories.LoadAsync(Runner, area, ProductKind.MenuItems);
        var inCategory = await Categories.ItemsAsync(Runner);

        foreach (var item in Items)
        {
            item.PropertyChanged -= OnItemChanged;
        }

        Items.Clear();
        foreach (var r in rows.Where(r => inCategory?.Contains(r.ProductId) != false))
        {
            var item = new MenuItemToggle(r);
            item.PropertyChanged += OnItemChanged;
            Items.Add(item);
        }

        IsEmpty = Items.Count == 0;
        Summarise();
    }

    private void Summarise()
    {
        var soldOut = Items.Count(i => !i.Available);
        SummaryText = Items.Count == 0 ? string.Empty : $"{Items.Count - soldOut} available · {soldOut} sold out";
    }

    private async void OnItemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MenuItemToggle.Available) || sender is not MenuItemToggle item || item.Quiet)
        {
            return;
        }

        var available = item.Available;
        var ok = await RunAsync(async (sp, approvalId) =>
        {
            await sp.GetRequiredService<FoodHandler>().SetAvailabilityAsync(new SetMenuAvailabilityCommand([item.Row.ProductId], available, approvalId));
        });
        if (!ok)
        {
            // Refused (no right, or approval cancelled): put the switch back.
            item.Quiet = true;
            item.Available = !available;
            item.Quiet = false;
        }
        else
        {
            Notify.Show(NoticeKind.Success, available ? $"{item.Title} is available." : $"{item.Title} is sold out.");
        }

        Summarise();
    }

    /// <summary>Start of the day: every dish on the list is available again.</summary>
    [RelayCommand]
    private async Task AllAvailableAsync()
    {
        var ids = Items.Where(i => !i.Available).Select(i => i.Row.ProductId).ToList();
        if (ids.Count == 0)
        {
            InfoMessage = "Everything is already available.";
            return;
        }

        if (!await navigator.ConfirmAsync("Today's menu", $"Mark all {ids.Count} sold-out dishes available again?"))
        {
            return;
        }

        if (await RunAsync((sp, approvalId) =>
                sp.GetRequiredService<FoodHandler>().SetAvailabilityAsync(new SetMenuAvailabilityCommand(ids, true, approvalId))) > 0)
        {
            await LoadAsync();
            Notify.Show(NoticeKind.Success, "Everything is available.");
        }
    }

    [RelayCommand]
    private Task AddMenuItemAsync() => navigator.GoToAsync(Routes.ProductEdit,
        AreaQuery.With(Area, (Routes.TypeParameter, ProductType.Menu)));
}

using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Food;

namespace UniversalPOS.App.ViewModels;

/// <summary>One size while it is edited.</summary>
public sealed partial class SizeEditor : ObservableObject
{
    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PriceText { get; set; } = string.Empty;
}

/// <summary>Sizes of a menu item with their own prices (docs/SPRINT-12.md §3): pick the item, then give each size a price.</summary>
public sealed partial class ItemSizesViewModel(CommandRunner runner) : PageViewModel(runner)
{
    private static readonly string[] Usual = ["Small", "Medium", "Large"];
    private FoodProductRef? _item;

    public ObservableCollection<MenuItemRow> Items { get; } = [];

    public CategoryFilter Categories => field ??= new(FindAsync);

    public ObservableCollection<SizeEditor> Sizes { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasItem))]
    public partial string? ItemTitle { get; set; }

    public bool HasItem => ItemTitle is not null;

    [ObservableProperty]
    public partial bool NoItems { get; set; }

    public async Task LoadAsync()
    {
        await FindAsync();
    }

    [RelayCommand]
    private async Task FindAsync()
    {
        var text = SearchText;
        var rows = await RunAsync((sp, _) => sp.GetRequiredService<FoodHandler>().ListMenuAsync(text));
        if (rows is null)
        {
            return;
        }

        await Categories.LoadAsync(Runner, null, ProductKind.MenuItems);
        var inCategory = await Categories.ItemsAsync(Runner);
        Items.Clear();
        foreach (var r in rows.Where(r => inCategory?.Contains(r.ProductId) != false))
        {
            Items.Add(r);
        }

        NoItems = Items.Count == 0;
    }

    [RelayCommand]
    private async Task ChooseAsync(MenuItemRow? row)
    {
        if (row is null)
        {
            return;
        }

        var sizes = await RunAsync((sp, _) => sp.GetRequiredService<FastFoodHandler>().GetSizesAsync(row.ProductId));
        if (sizes is null)
        {
            return;
        }

        _item = new FoodProductRef(row.ProductId, row.Sku, row.Name);
        ItemTitle = row.Name;
        Sizes.Clear();
        foreach (var s in sizes)
        {
            Sizes.Add(new SizeEditor { Name = s.Name, PriceText = s.Price?.ToString("0.00", CultureInfo.CurrentCulture) ?? string.Empty });
        }
    }

    /// <summary>Small, Medium, Large in one tap: only the prices are left to type.</summary>
    [RelayCommand]
    private void AddUsual()
    {
        foreach (var name in Usual.Where(n => Sizes.All(s => !string.Equals(s.Name.Trim(), n, StringComparison.OrdinalIgnoreCase))))
        {
            Sizes.Add(new SizeEditor { Name = name });
        }
    }

    [RelayCommand]
    private void AddSize() => Sizes.Add(new SizeEditor());

    [RelayCommand]
    private void RemoveSize(SizeEditor? size)
    {
        if (size is not null)
        {
            Sizes.Remove(size);
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (_item is not { } item)
        {
            return;
        }

        var sizes = new List<SizeInput>();
        foreach (var s in Sizes.Where(s => !string.IsNullOrWhiteSpace(s.Name) || !string.IsNullOrWhiteSpace(s.PriceText)))
        {
            if (!Numbers.TryParse(s.PriceText, out var price))
            {
                ErrorMessage = $"{(string.IsNullOrWhiteSpace(s.Name) ? "A size" : s.Name.Trim())}: enter its price, for example 95.";
                return;
            }

            sizes.Add(new SizeInput(s.Name, price));
        }

        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<FastFoodHandler>().SaveSizesAsync(new SaveSizesCommand(item.Id, sizes, approvalId))))
        {
            Notify.Show(NoticeKind.Success, sizes.Count == 0 ? $"{item.Name} has one price again." : $"{item.Name} is sold by size: {string.Join(", ", sizes.Select(s => s.Name.Trim()))}.",
                "Sizes saved");
            await FindAsync();
        }
    }
}

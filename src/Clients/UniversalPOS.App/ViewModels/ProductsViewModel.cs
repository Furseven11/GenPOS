using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Identity;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>Product list: search by name or SKU, or scan a barcode to open the product.</summary>
public sealed partial class ProductsViewModel(CommandRunner runner, INavigator navigator, ICurrentSession session) : PageViewModel(runner)
{
    public ObservableCollection<ListRow> Products { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowInactive { get; set; }

    [ObservableProperty]
    public partial ListRow? SelectedProduct { get; set; }

    [ObservableProperty]
    public partial bool CanManage { get; set; }

    [ObservableProperty]
    public partial string ResultInfo { get; set; } = string.Empty;

    public Task LoadAsync()
    {
        CanManage = session.Current?.Has(Permissions.CatalogManage) == true;
        return SearchAsync();
    }

    partial void OnShowInactiveChanged(bool value) => _ = SearchAsync();

    [RelayCommand]
    private async Task SearchAsync()
    {
        SelectedProduct = null;
        var text = SearchText.Trim();
        var showInactive = ShowInactive;
        var result = await RunAsync(async (sp, _) =>
        {
            var lookup = sp.GetRequiredService<ProductLookup>();

            // A scanned barcode (scanners type the code and press Enter) opens the product straight away.
            var byBarcode = text.Length >= 6 && !text.Contains(' ', StringComparison.Ordinal)
                ? await lookup.FindByBarcodeAsync(text)
                : null;
            var list = byBarcode is null ? await lookup.SearchAsync(text, null, showInactive, 200) : [];
            return (byBarcode, list);
        });
        if (result.byBarcode is { } hit)
        {
            SearchText = string.Empty;
            await navigator.GoToAsync(Routes.ProductEdit, new Dictionary<string, object> { [Routes.IdParameter] = hit.ProductId });
            return;
        }

        if (result.list is null)
        {
            return;
        }

        Products.Clear();
        foreach (var p in result.list)
        {
            var state = p.IsActive ? string.Empty : " · inactive";
            Products.Add(new ListRow(p.Id, p.Name, $"{p.Sku} · {Numbers.Money(p.Price)} / {p.UnitCode}{state}"));
        }

        ResultInfo = result.list.Count switch
        {
            0 when text.Length > 0 => "No product matches.",
            0 => "No products yet.",
            200 => "Showing the first 200. Type more to narrow the list.",
            _ => $"{result.list.Count} product(s)",
        };
    }

    [RelayCommand]
    private async Task OpenSelectedAsync()
    {
        if (SelectedProduct is { } row)
        {
            SelectedProduct = null;
            await navigator.GoToAsync(Routes.ProductEdit, new Dictionary<string, object> { [Routes.IdParameter] = row.Id });
        }
    }

    [RelayCommand]
    private Task AddAsync() => navigator.GoToAsync(Routes.ProductEdit);
}

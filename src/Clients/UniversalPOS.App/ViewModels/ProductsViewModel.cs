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
public sealed partial class ProductsViewModel(CommandRunner runner, INavigator navigator, ICurrentSession session,
    UniversalPOS.App.Hardware.IPrinterSettingsStore printerSettings, UniversalPOS.Application.Abstractions.Hardware.IReceiptPrinterService printer,
    Microsoft.Extensions.Logging.ILogger<ProductsViewModel> logger) : PageViewModel(runner)
{
    /// <summary>Most labels printed in one go, so a mistaken tap can't empty a paper roll.</summary>
    private const int MaxLabels = 50;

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
        var showStock = session.Current?.Has(Permissions.InventoryView) == true;
        var result = await RunAsync(async (sp, _) =>
        {
            var lookup = sp.GetRequiredService<ProductLookup>();

            // A scanned barcode (scanners type the code and press Enter) opens the product straight away.
            var byBarcode = text.Length >= 6 && !text.Contains(' ', StringComparison.Ordinal)
                ? await lookup.FindByBarcodeAsync(text)
                : null;
            var list = byBarcode is null ? await lookup.SearchAsync(text, null, showInactive, 200) : [];
            var stock = showStock && list.Count > 0
                ? await sp.GetRequiredService<UniversalPOS.Application.Inventory.InventoryQueries>().OnHandAsync(list.Select(p => p.Id).ToList())
                : new Dictionary<Guid, UniversalPOS.Application.Inventory.OnHandSummary>();
            return (byBarcode, list, stock);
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
            var stock = result.stock.TryGetValue(p.Id, out var s) ? s.Status switch
            {
                UniversalPOS.Domain.Inventory.StockStatus.Out => " · OUT OF STOCK",
                UniversalPOS.Domain.Inventory.StockStatus.Low => $" · {s.OnHandText} left (low)",
                _ => $" · {s.OnHandText} on hand",
            } : string.Empty;
            Products.Add(new ListRow(p.Id, p.Name, $"{p.Sku} · {Numbers.Money(p.Price)} / {p.UnitCode}{stock}{state}"));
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

    /// <summary>Prints a barcode label for every product in the list (search first to pick them).</summary>
    [RelayCommand]
    private async Task PrintLabelsAsync()
    {
        var settings = printerSettings.Get();
        if (!settings.CanPrint)
        {
            ErrorMessage = "No printer is set up on this device. Set one up in Settings › Printer.";
            return;
        }

        if (Products.Count == 0)
        {
            ErrorMessage = "Search for the products first; labels print for the products in the list.";
            return;
        }

        if (Products.Count > MaxLabels)
        {
            ErrorMessage = $"Labels print for at most {MaxLabels} products at a time. Type more in the search to narrow the list.";
            return;
        }

        if (!await navigator.ConfirmAsync("Print labels", $"Print {Products.Count} label(s), one for each product in the list?"))
        {
            return;
        }

        var ids = Products.Select(p => p.Id).ToList();
        var labels = await RunAsync((sp, _) => sp.GetRequiredService<ProductLookup>().LabelsAsync(ids));
        if (labels is null)
        {
            return;
        }

        var error = await DocumentOutput.PrintAsync(printer, logger, ProductLabels.ToReceipt(labels, settings.PaperWidth, settings.LabelStyle), false);
        ErrorMessage = error;
        ResultInfo = error is null ? $"{labels.Count} label(s) sent to the printer." : ResultInfo;
    }
}

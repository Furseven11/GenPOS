using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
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

    /// <summary>The business this screen was opened for; null lists the whole store.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading))]
    public partial BusinessArea? Area { get; set; }

    /// <summary>Menu items only, or goods and supplies only.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading), nameof(AddText))]
    public partial ProductKind Kind { get; set; }

    /// <summary>Lists the products <see cref="Area"/> does not have yet; a tap brings one in.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading), nameof(CanAdd), nameof(CanPrintLabels), nameof(Hint), nameof(HasHint))]
    public partial bool Picking { get; set; }

    public string Heading => Picking && Area is { } a ? $"Use in {BusinessAreas.Title(a)}" : AreaQuery.Heading(Area, Kind switch
    {
        ProductKind.MenuItems => "Menu items and prices",
        ProductKind.Goods when Area is BusinessArea.Carinderia or BusinessArea.FastFood => "Supplies",
        _ => "Products and prices",
    });

    public string AddText => Kind switch
    {
        ProductKind.MenuItems => "Add menu item",
        ProductKind.Goods => "Add supply",
        _ => "Add product",
    };

    public string? Hint => Picking ? "Tap a product to use it here too. It stays where it is now, with the same stock." : null;

    public bool HasHint => Hint is not null;

    public bool CanAdd => CanManage && !Picking;

    public bool CanPrintLabels => !Picking;

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowInactive { get; set; }

    [ObservableProperty]
    public partial ListRow? SelectedProduct { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAdd))]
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
        var (area, kind, picking) = (Area, Kind, Picking);
        var showStock = session.Current?.Has(Permissions.InventoryView) == true;
        var result = await RunAsync(async (sp, _) =>
        {
            var lookup = sp.GetRequiredService<ProductLookup>();

            // A scanned barcode (scanners type the code and press Enter) opens the product straight away.
            var byBarcode = text.Length >= 6 && !text.Contains(' ', StringComparison.Ordinal)
                ? await lookup.FindByBarcodeAsync(text)
                : null;
            var list = byBarcode is null ? await lookup.SearchAsync(text, null, showInactive, 200,
                area: picking ? null : area, kind: kind, exceptArea: picking && area is { } a ? a : BusinessArea.None) : [];
            var stock = showStock && list.Count > 0
                ? await sp.GetRequiredService<UniversalPOS.Application.Inventory.InventoryQueries>().OnHandAsync(list.Select(p => p.Id).ToList())
                : new Dictionary<Guid, UniversalPOS.Application.Inventory.OnHandSummary>();
            return (byBarcode, list, stock);
        });
        if (result.byBarcode is { } hit)
        {
            SearchText = string.Empty;
            await OpenOrUseAsync(hit.ProductId, hit.Name);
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
            0 when picking => "Every product is already here.",
            0 => "Nothing here yet.",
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
            await OpenOrUseAsync(row.Id, row.Title);
        }
    }

    [RelayCommand]
    private Task AddAsync() => Kind == ProductKind.Any
        ? navigator.GoToAsync(Routes.ProductEdit, AreaQuery.With(Area))
        : navigator.GoToAsync(Routes.ProductEdit, AreaQuery.With(Area, (Routes.TypeParameter, Kind == ProductKind.MenuItems ? ProductType.Menu : ProductType.Stock)));

    private async Task OpenOrUseAsync(Guid id, string name)
    {
        if (!Picking || Area is not { } area)
        {
            await navigator.GoToAsync(Routes.ProductEdit, AreaQuery.With(Area, (Routes.IdParameter, id)));
            return;
        }

        var added = await RunAsync<object>(async (sp, approvalId) =>
            await sp.GetRequiredService<ProductManagementHandler>().AddToAreaAsync(new AddToAreaCommand([id], area, approvalId)));
        if (added is int count)
        {
            Notify.Show(NoticeKind.Success, count > 0 ? $"{name} is now in {BusinessAreas.Title(area)} too." : $"{name} is already in {BusinessAreas.Title(area)}.");
            await SearchAsync();
        }
    }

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

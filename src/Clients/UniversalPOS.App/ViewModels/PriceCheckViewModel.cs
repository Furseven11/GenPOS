using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>
/// Scan or type a barcode, SKU or name and see the product, unit and price at this store. Works offline.
/// </summary>
public sealed partial class PriceCheckViewModel : PageViewModel
{
    private readonly KeyboardWedgeScanner _scanner;
    private readonly INavigator _navigator;
    private readonly IUiDispatcher _dispatcher;
    private readonly ICurrentSession _session;
    private readonly UniversalPOS.App.Services.ICameraScanner _camera;

    public bool CanScanWithCamera => _camera.IsSupported;

    [RelayCommand]
    private async Task CameraScanAsync()
    {
        var code = await ScanWithCameraAsync(_camera, "Price check");
        if (code is not null)
        {
            _scanner.Submit(code);
        }
    }

    public PriceCheckViewModel(CommandRunner runner, KeyboardWedgeScanner scanner, INavigator navigator, IUiDispatcher dispatcher,
        ICurrentSession session, UniversalPOS.App.Services.ICameraScanner camera)
        : base(runner)
    {
        _camera = camera;
        _scanner = scanner;
        _navigator = navigator;
        _dispatcher = dispatcher;
        _session = session;
    }

    [ObservableProperty]
    public partial string ScanInput { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    public partial string? ProductName { get; set; }

    public bool HasResult => ProductName is not null;

    [ObservableProperty]
    public partial string PriceText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Detail { get; set; } = string.Empty;

    [ObservableProperty]
    public partial Guid? ProductId { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAddScanned))]
    public partial string? UnknownBarcode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAddScanned))]
    public partial bool CanManage { get; set; }

    public bool CanAddScanned => CanManage && UnknownBarcode is not null;

    /// <summary>Products whose name or SKU matched typed text (when it was not a barcode).</summary>
    public System.Collections.ObjectModel.ObservableCollection<ProductListItem> Matches { get; } = [];

    /// <summary>For an item without a barcode: tap its category and pick it from the list.</summary>
    public CategoryFilter Categories => field ??= new(BrowseAsync);

    private async Task BrowseAsync()
    {
        Matches.Clear();
        HasMatches = false;
        InfoMessage = null;
        if (Categories.SelectedId is not { } category)
        {
            return;
        }

        foreach (var item in await RunAsync((sp, _) => sp.GetRequiredService<ProductLookup>().SearchAsync(null, category, take: 200)) ?? [])
        {
            Matches.Add(item);
        }

        HasMatches = Matches.Count > 0;
    }

    [ObservableProperty]
    public partial bool HasMatches { get; set; }

    /// <summary>Listens to the scanner while the screen is shown.</summary>
    public void Load()
    {
        CanManage = _session.Current?.Has(Permissions.CatalogManage) == true;
        _scanner.BarcodeScanned -= OnBarcodeScanned;
        _scanner.BarcodeScanned += OnBarcodeScanned;
        _ = Categories.LoadAsync(Runner, null);
    }

    public void Unload() => _scanner.BarcodeScanned -= OnBarcodeScanned;

    /// <summary>Keyboard-wedge scanners "type" the code and press Enter in the focused field.</summary>
    [RelayCommand]
    private void Submit()
    {
        _scanner.Submit(ScanInput);
        ScanInput = string.Empty;
    }

    private void OnBarcodeScanned(object? sender, BarcodeScannedEventArgs e) => _dispatcher.Post(() => _ = LookUpAsync(e.Code));

    private async Task LookUpAsync(string code)
    {
        var hit = await RunAsync((sp, _) => sp.GetRequiredService<ProductLookup>().FindByBarcodeAsync(code));
        if (HasError)
        {
            return;
        }

        Matches.Clear();
        HasMatches = false;
        if (hit is null)
        {
            ProductName = null;
            ProductId = null;
            var found = await RunAsync((sp, _) => sp.GetRequiredService<ProductLookup>().SearchAsync(code, take: 30));
            if (found is { Count: 1 })
            {
                UnknownBarcode = null;
                Show(found[0]);
                return;
            }

            if (found is { Count: > 1 })
            {
                UnknownBarcode = null;
                foreach (var item in found)
                {
                    Matches.Add(item);
                }

                HasMatches = true;
                InfoMessage = $"{found.Count} products match \"{code.Trim()}\". Tap one.";
                return;
            }

            UnknownBarcode = code.Trim().ToUpperInvariant();
            InfoMessage = $"No product has the barcode, SKU or name {UnknownBarcode}.";
            return;
        }

        UnknownBarcode = null;
        ProductId = hit.ProductId;
        ProductName = hit.Name;
        PriceText = $"{Numbers.Money(hit.Price)} / {hit.UnitCode}";
        var tax = hit.TaxKind switch
        {
            TaxKind.Vat => $"VAT {hit.TaxRate:P0}",
            TaxKind.VatExempt => "VAT-exempt",
            _ => "Zero-rated",
        };
        var pack = hit.QuantityInBase == 1 ? string.Empty : $" · {Numbers.Quantity(hit.QuantityInBase)} base units";
        var source = hit.PriceSource == PriceSource.StoreList ? " · branch price" : string.Empty;
        var inactive = hit.IsActive ? string.Empty : " · INACTIVE, not for sale";
        Detail = $"{hit.Sku} · {tax}{pack}{source}{inactive}";

        // One item can have another price in another service.
        var on = AppChrome.Current?.Businesses.Select(b => b.Area).ToList() ?? [];
        if (on.Count > 1)
        {
            var (prices, _) = await Runner.RunAsync(async (sp, _) =>
            {
                var lookup = sp.GetRequiredService<ProductLookup>();
                var list = new List<(string Service, decimal? Price)>();
                foreach (var service in BusinessAreas.Each((await lookup.GetDetailsAsync(hit.ProductId)).Areas).Where(on.Contains))
                {
                    var of = await lookup.GetDetailsAsync(hit.ProductId, service: service);
                    list.Add((BusinessAreas.Title(service), of.Units.First(u => u.UnitId == hit.UnitId).Price));
                }

                return list;
            });
            if (ProductId == hit.ProductId && prices is not null && prices.Select(p => p.Price).Distinct().Count() > 1)
            {
                Detail += "\n" + string.Join(" · ", prices.Select(p => $"{p.Service} {Numbers.Money(p.Price)}"));
            }
        }
    }

    [RelayCommand]
    private void PickMatch(ProductListItem? item)
    {
        if (item is null)
        {
            return;
        }

        Matches.Clear();
        HasMatches = false;
        InfoMessage = null;
        Show(item);
    }

    private void Show(ProductListItem item)
    {
        ProductId = item.Id;
        ProductName = item.Name;
        PriceText = item.Price is { } price ? $"{Numbers.Money(price)} / {item.UnitCode}" : $"No price / {item.UnitCode}";
        Detail = item.IsActive ? item.Sku : $"{item.Sku} · INACTIVE, not for sale";
    }

    [RelayCommand]
    private Task OpenProductAsync() => ProductId is { } id
        ? _navigator.GoToAsync(Routes.ProductEdit, new Dictionary<string, object> { [Routes.IdParameter] = id })
        : Task.CompletedTask;

    [RelayCommand]
    private Task AddScannedAsync() => UnknownBarcode is { } code
        ? _navigator.GoToAsync(Routes.ProductEdit, new Dictionary<string, object> { [Routes.BarcodeParameter] = code })
        : Task.CompletedTask;
}

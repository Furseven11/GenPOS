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

/// <summary>Scan or type a barcode and see the product, unit and price at this store. Works offline.</summary>
public sealed partial class PriceCheckViewModel : PageViewModel
{
    private readonly KeyboardWedgeScanner _scanner;
    private readonly INavigator _navigator;
    private readonly IUiDispatcher _dispatcher;
    private readonly ICurrentSession _session;

    public PriceCheckViewModel(CommandRunner runner, KeyboardWedgeScanner scanner, INavigator navigator, IUiDispatcher dispatcher,
        ICurrentSession session)
        : base(runner)
    {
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

    /// <summary>Listens to the scanner while the screen is shown.</summary>
    public void Load()
    {
        CanManage = _session.Current?.Has(Permissions.CatalogManage) == true;
        _scanner.BarcodeScanned -= OnBarcodeScanned;
        _scanner.BarcodeScanned += OnBarcodeScanned;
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

        if (hit is null)
        {
            ProductName = null;
            ProductId = null;
            UnknownBarcode = code.Trim().ToUpperInvariant();
            InfoMessage = $"No product has barcode {UnknownBarcode}.";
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
        var source = hit.PriceSource == PriceSource.StoreList ? " · store price" : string.Empty;
        var inactive = hit.IsActive ? string.Empty : " · INACTIVE, not for sale";
        Detail = $"{hit.Sku} · {tax}{pack}{source}{inactive}";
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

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

/// <summary>A unit of the product with its prices.</summary>
public sealed record ProductUnitRow(Guid UnitId, string Title, string PriceLine, string? Scheduled, bool IsBase)
{
    public bool HasScheduled => !string.IsNullOrEmpty(Scheduled);

    public bool CanRemove => !IsBase;
}

public sealed record ProductBarcodeRow(string Code, string UnitCode);

/// <summary>
/// Add a product (details, first barcode and price) or edit one: details, pack sizes, barcodes and prices.
/// Every change is checked again by the Application layer (catalog.manage / prices.manage, with manager approval).
/// </summary>
public sealed partial class ProductEditViewModel(CommandRunner runner, INavigator navigator, ICurrentSession session) : PageViewModel(runner)
{
    private static readonly Option[] TypeOptions =
    [
        new(new Guid("00000000-0000-0000-0000-000000000001"), "Stock item (counted)"),
        new(new Guid("00000000-0000-0000-0000-000000000002"), "Non-stock item"),
        new(new Guid("00000000-0000-0000-0000-000000000003"), "Service"),
    ];

    public ObservableCollection<Option> Types { get; } = new(TypeOptions);

    public ObservableCollection<Option> AllUnits { get; } = [];

    public ObservableCollection<Option> TaxCategories { get; } = [];

    public ObservableCollection<Option> Categories { get; } = [];

    public ObservableCollection<Option> Brands { get; } = [];

    /// <summary>Units the product already has (for barcodes and prices).</summary>
    public ObservableCollection<Option> ProductUnits { get; } = [];

    public ObservableCollection<ProductUnitRow> UnitRows { get; } = [];

    public ObservableCollection<ProductBarcodeRow> BarcodeRows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNew), nameof(IsExisting), nameof(Heading))]
    public partial Guid? ProductId { get; set; }

    public bool IsNew => ProductId is null;

    public bool IsExisting => ProductId is not null;

    public string Heading => IsNew ? "Add product" : "Edit product";

    [ObservableProperty]
    public partial bool CanManage { get; set; }

    [ObservableProperty]
    public partial bool CanSetPrices { get; set; }

    [ObservableProperty]
    public partial string Sku { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ReceiptName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial Option? SelectedType { get; set; }

    [ObservableProperty]
    public partial Option? SelectedBaseUnit { get; set; }

    [ObservableProperty]
    public partial Option? SelectedTax { get; set; }

    [ObservableProperty]
    public partial Option? SelectedCategory { get; set; }

    [ObservableProperty]
    public partial Option? SelectedBrand { get; set; }

    [ObservableProperty]
    public partial bool AllowPriceOverride { get; set; }

    [ObservableProperty]
    public partial bool IsActive { get; set; } = true;

    /// <summary>New product only: first barcode and default price of the base unit.</summary>
    [ObservableProperty]
    public partial string FirstBarcode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FirstPrice { get; set; } = string.Empty;

    [ObservableProperty]
    public partial Option? PackUnit { get; set; }

    [ObservableProperty]
    public partial string PackQuantity { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewBarcode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial Option? BarcodeUnit { get; set; }

    [ObservableProperty]
    public partial Option? PriceUnit { get; set; }

    [ObservableProperty]
    public partial string NewPrice { get; set; } = string.Empty;

    /// <summary>Set the price for this store only instead of all stores.</summary>
    [ObservableProperty]
    public partial bool PriceForThisStore { get; set; }

    [ObservableProperty]
    public partial bool PriceLater { get; set; }

    [ObservableProperty]
    public partial DateTime? PriceDate { get; set; }

    public async Task LoadAsync(Guid? productId, string? barcode)
    {
        ProductId = productId;
        CanManage = session.Current?.Has(Permissions.CatalogManage) == true;
        CanSetPrices = session.Current?.Has(Permissions.PricesManage) == true || CanManage;
        PriceDate = DateTime.Today.AddDays(1);
        var data = await RunAsync(async (sp, _) =>
        {
            var setup = sp.GetRequiredService<CatalogSetupHandler>();
            var units = await setup.ListUnitsAsync();
            var taxes = await setup.ListTaxCategoriesAsync();
            var categories = await setup.ListCategoriesAsync();
            var brands = await setup.ListBrandsAsync();
            var details = productId is { } id ? await sp.GetRequiredService<ProductLookup>().GetDetailsAsync(id) : null;
            return (units, taxes, categories, brands, details);
        });
        if (data.units is null || data.taxes is null || data.categories is null || data.brands is null)
        {
            return;
        }

        var d = data.details;
        Replace(AllUnits, data.units.Where(u => u.IsActive || d?.Units.Any(x => x.UnitId == u.Id) == true)
            .Select(u => new Option(u.Id, $"{u.Code} — {u.Name}")));
        Replace(TaxCategories, data.taxes.Select(t => new Option(t.Id, t.CurrentRate > 0 ? $"{t.Name} ({t.CurrentRate:P0})" : t.Name)));
        Replace(Categories, [Option.None(), .. data.categories.Where(c => c.IsActive || c.Id == d?.CategoryId).Select(c => new Option(c.Id, c.Path))]);
        Replace(Brands, [Option.None(), .. data.brands.Where(b => b.IsActive || b.Id == d?.BrandId).Select(b => new Option(b.Id, b.Name))]);

        if (d is null)
        {
            SelectedType = Types[0];
            SelectedBaseUnit = AllUnits.FirstOrDefault(u => u.Title.StartsWith("PC ", StringComparison.Ordinal)) ?? AllUnits.FirstOrDefault();
            SelectedTax = TaxCategories.FirstOrDefault();
            SelectedCategory = Categories[0];
            SelectedBrand = Brands[0];
            FirstBarcode = barcode ?? string.Empty;
            return;
        }

        Show(d);
    }

    private void Show(ProductDetails d)
    {
        Sku = d.Sku;
        Name = d.Name;
        ReceiptName = d.ReceiptName;
        SelectedType = Types[(int)d.Type - 1];
        SelectedBaseUnit = AllUnits.FirstOrDefault(u => u.Id == d.BaseUnitId);
        SelectedTax = TaxCategories.FirstOrDefault(t => t.Id == d.TaxCategoryId);
        SelectedCategory = Categories.FirstOrDefault(c => c.Id == (d.CategoryId ?? Guid.Empty)) ?? Categories[0];
        SelectedBrand = Brands.FirstOrDefault(b => b.Id == (d.BrandId ?? Guid.Empty)) ?? Brands[0];
        AllowPriceOverride = d.AllowPriceOverride;
        IsActive = d.IsActive;

        var baseCode = d.Units.FirstOrDefault(u => u.IsBase)?.UnitCode ?? string.Empty;
        Replace(UnitRows, d.Units.Select(u => new ProductUnitRow(
            u.UnitId,
            u.IsBase ? $"{u.UnitCode} (base unit)" : $"{u.UnitCode} = {Numbers.Quantity(u.QuantityInBase)} {baseCode}",
            PriceLine(u),
            u.Scheduled.Count == 0
                ? null
                : string.Join("\n", u.Scheduled.Select(s =>
                    $"From {s.EffectiveFrom.ToLocalTime():MMM d, yyyy h:mm tt}: {(s.Amount is null ? "back to the all-stores price" : Numbers.Money(s.Amount))}"
                    + (s.StoreList ? " (this store)" : string.Empty))),
            u.IsBase)));
        Replace(BarcodeRows, d.Barcodes.Select(b => new ProductBarcodeRow(b.Code, b.UnitCode)));
        Replace(ProductUnits, d.Units.Select(u => new Option(u.UnitId, u.UnitCode)));
        BarcodeUnit = ProductUnits.FirstOrDefault(u => u.Id == BarcodeUnit?.Id) ?? ProductUnits.FirstOrDefault();
        PriceUnit = ProductUnits.FirstOrDefault(u => u.Id == PriceUnit?.Id) ?? ProductUnits.FirstOrDefault();
        PackUnit = null;
        PackQuantity = NewBarcode = NewPrice = string.Empty;
    }

    private static string PriceLine(ProductUnitDetails u)
    {
        if (u.StorePrice is not null)
        {
            return $"{Numbers.Money(u.StorePrice)} at this store (all stores: {Numbers.Money(u.DefaultPrice)})";
        }

        return Numbers.Money(u.DefaultPrice);
    }

    private async Task ReloadAsync()
    {
        if (ProductId is not { } id)
        {
            return;
        }

        var d = await RunAsync((sp, _) => sp.GetRequiredService<ProductLookup>().GetDetailsAsync(id));
        if (d is not null)
        {
            Show(d);
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var type = (ProductType)(Array.IndexOf(TypeOptions, SelectedType ?? TypeOptions[0]) + 1);
        var tax = SelectedTax?.Id ?? Guid.Empty;
        var category = SelectedCategory?.IdOrNull;
        var brand = SelectedBrand?.IdOrNull;
        var receipt = string.IsNullOrWhiteSpace(ReceiptName) ? null : ReceiptName;
        if (ProductId is { } id)
        {
            if (await RunAsync((sp, approvalId) => sp.GetRequiredService<ProductManagementHandler>().UpdateAsync(
                    new UpdateProductCommand(id, Name, receipt, type, tax, category, brand, AllowPriceOverride, approvalId))))
            {
                await ReloadAsync();
                InfoMessage = "Saved.";
            }

            return;
        }

        decimal? price = null;
        if (!string.IsNullOrWhiteSpace(FirstPrice))
        {
            if (!Numbers.TryParse(FirstPrice, out var p))
            {
                ErrorMessage = "Enter the price as a number, e.g. 25.00.";
                return;
            }

            price = p;
        }

        var baseUnit = SelectedBaseUnit?.Id ?? Guid.Empty;
        var barcode = string.IsNullOrWhiteSpace(FirstBarcode) ? null : FirstBarcode;
        var newId = await RunAsync((sp, approvalId) => sp.GetRequiredService<ProductManagementHandler>().CreateAsync(
            new CreateProductCommand(Sku, Name, receipt, type, baseUnit, tax, category, brand, AllowPriceOverride, barcode, price, approvalId)));
        if (newId != Guid.Empty)
        {
            ProductId = newId;
            await ReloadAsync();
            InfoMessage = "Product added. You can now add pack sizes, more barcodes and prices.";
        }
    }

    [RelayCommand]
    private async Task ToggleActiveAsync()
    {
        if (ProductId is not { } id)
        {
            return;
        }

        var active = !IsActive;
        if (!active && !await navigator.ConfirmAsync("Deactivate product", $"Stop selling {Name}? It stays in reports and can be reactivated."))
        {
            return;
        }

        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<ProductManagementHandler>().SetActiveAsync(
                new SetProductActiveCommand(id, active, approvalId))))
        {
            await ReloadAsync();
        }
    }

    [RelayCommand]
    private async Task AddPackSizeAsync()
    {
        if (ProductId is not { } id || PackUnit is not { } unit)
        {
            ErrorMessage = "Choose the pack unit.";
            return;
        }

        if (!Numbers.TryParse(PackQuantity, out var qty))
        {
            ErrorMessage = "Enter how many base units the pack holds.";
            return;
        }

        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<ProductManagementHandler>().AddPackSizeAsync(
                new AddPackSizeCommand(id, unit.Id, qty, approvalId))))
        {
            await ReloadAsync();
        }
    }

    [RelayCommand]
    private async Task RemovePackSizeAsync(ProductUnitRow? row)
    {
        if (ProductId is not { } id || row is null || row.IsBase)
        {
            return;
        }

        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<ProductManagementHandler>().RemovePackSizeAsync(
                new RemovePackSizeCommand(id, row.UnitId, approvalId))))
        {
            await ReloadAsync();
        }
    }

    [RelayCommand]
    private async Task GenerateBarcodeAsync()
    {
        var code = await RunAsync((sp, _) => sp.GetRequiredService<ProductManagementHandler>().GenerateBarcodeAsync());
        if (code is not null)
        {
            if (IsNew)
            {
                FirstBarcode = code;
            }
            else
            {
                NewBarcode = code;
            }
        }
    }

    [RelayCommand]
    private async Task AddBarcodeAsync()
    {
        if (ProductId is not { } id || BarcodeUnit is not { } unit)
        {
            return;
        }

        var code = NewBarcode;
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<ProductManagementHandler>().AddBarcodeAsync(
                new AddBarcodeCommand(id, code, unit.Id, approvalId))) is not null)
        {
            await ReloadAsync();
        }
    }

    [RelayCommand]
    private async Task RemoveBarcodeAsync(ProductBarcodeRow? row)
    {
        if (ProductId is not { } id || row is null
            || !await navigator.ConfirmAsync("Remove barcode", $"Remove barcode {row.Code} from {Name}?"))
        {
            return;
        }

        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<ProductManagementHandler>().RemoveBarcodeAsync(
                new RemoveBarcodeCommand(id, row.Code, approvalId))))
        {
            await ReloadAsync();
        }
    }

    [RelayCommand]
    private Task SetPriceAsync()
    {
        if (!Numbers.TryParse(NewPrice, out var amount))
        {
            ErrorMessage = "Enter the price as a number, e.g. 25.00.";
            return Task.CompletedTask;
        }

        return SavePriceAsync(amount);
    }

    /// <summary>This store goes back to the all-stores price (from now or the chosen date).</summary>
    [RelayCommand]
    private Task UseAllStoresPriceAsync() => SavePriceAsync(null, storeList: true);

    private async Task SavePriceAsync(decimal? amount, bool? storeList = null)
    {
        if (ProductId is not { } id || PriceUnit is not { } unit)
        {
            return;
        }

        DateTimeOffset? from = null;
        if (PriceLater)
        {
            if (PriceDate is not { } date)
            {
                ErrorMessage = "Choose the date the price starts.";
                return;
            }

            // Starts at midnight (device time) of the chosen day.
            from = new DateTimeOffset(DateTime.SpecifyKind(date.Date, DateTimeKind.Local)).ToUniversalTime();
        }

        var forStore = storeList ?? PriceForThisStore;
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<PriceManagementHandler>().SetPriceAsync(
                new SetPriceCommand(id, unit.Id, amount, from, forStore, approvalId))) != Guid.Empty)
        {
            await ReloadAsync();
            InfoMessage = from is null ? "Price saved." : $"Price scheduled from {PriceDate:MMM d, yyyy}.";
        }
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }
}

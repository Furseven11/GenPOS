using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Services;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Navigation;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Gadgets;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>A unit of the product with its prices.</summary>
public sealed record ProductUnitRow(Guid UnitId, string Title, string PriceLine, string? Scheduled, bool IsBase)
{
    public bool HasScheduled => !string.IsNullOrEmpty(Scheduled);

    public bool CanRemove => !IsBase;
}

public sealed record ProductBarcodeRow(string Code, string UnitCode);

/// <summary>One editable quantity price ("from 10 SACK: ₱1,150 each", or the bundle "25 KG: ₱1,020 together").</summary>
public sealed partial class PriceBreakRow : ObservableObject
{
    [ObservableProperty]
    public partial string Quantity { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Price { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QuantityHint), nameof(PriceHint))]
    public partial bool Bundle { get; set; }

    public string QuantityHint => Bundle ? "Bundle quantity" : "From quantity";

    public string PriceHint => Bundle ? "Price for all" : "Price each";
}

/// <summary>One business the product can belong to, with its switch ("Used in").</summary>
public sealed partial class AreaChoice(BusinessHub hub) : ObservableObject
{
    public BusinessArea Area { get; } = hub.Area;

    public string Icon { get; } = hub.Icon;

    public string Title { get; } = hub.Title;

    [ObservableProperty]
    public partial bool IsOn { get; set; }
}

/// <summary>
/// Add a product (details, first barcode and price) or edit one: details, pack sizes, barcodes and prices.
/// Every change is checked again by the Application layer (catalog.manage / prices.manage, with manager approval).
/// </summary>
public sealed partial class ProductEditViewModel(CommandRunner runner, INavigator navigator, ICurrentSession session, IProductPhotoStore photos, ICameraScanner camera,
    UniversalPOS.App.Hardware.IPrinterSettingsStore printerSettings, UniversalPOS.Application.Abstractions.Hardware.IReceiptPrinterService printer,
    IFileExchange files, Microsoft.Extensions.Logging.ILogger<ProductEditViewModel> logger)
    : PageViewModel(runner)
{
    private IReadOnlyList<UnitPriceBreaks> _breaks = [];

    /// <summary>True once the user typed their own receipt name; until then it follows the product name.</summary>
    private bool _receiptNameEdited;
    private bool _settingReceiptName;

    private static readonly Option[] TypeOptions =
    [
        new(new Guid("00000000-0000-0000-0000-000000000001"), "Stock item (counted)"),
        new(new Guid("00000000-0000-0000-0000-000000000002"), "Non-stock item"),
        new(new Guid("00000000-0000-0000-0000-000000000003"), "Service"),
        new(new Guid("00000000-0000-0000-0000-000000000004"), "Menu item (food, no stock count)"),
    ];

    /// <summary>The businesses that are on; asked only when there are several (docs/SPRINT-15.md).</summary>
    public ObservableCollection<AreaChoice> Areas { get; } = [];

    public bool AsksAreas => AppChrome.Current?.Businesses.Count > 1;

    /// <summary>A new product opened in a service is of that service; only the others are asked (docs/SPRINT-39.md).</summary>
    private bool AsksOthers => IsNew && Area is not null;

    public string AreasText => AsksOthers ? $"Also used in (it is in {BusinessAreas.Title(Area!.Value)}; tick the others that use it too)" : "Used in (every service that sells or uses it)";

    public string AreasNote => "Each service has its own stock and can have its own price. A service you add starts with no stock: receive it there, or move some from another service.";

    /// <summary>Whose price and stock the page shows: the service it was opened in, else the product's first one.</summary>
    private BusinessArea? _service;

    /// <summary>The service whose form this is: the open one, or the only one of the business. Null = all of them.</summary>
    private BusinessArea? Only => Area ?? (AppChrome.Current?.Businesses is [var one] ? one.Area : null);

    [ObservableProperty]
    public partial bool AsksBrand { get; set; } = true;

    [ObservableProperty]
    public partial bool AsksWholesale { get; set; }

    [ObservableProperty]
    public partial string PriceTitle { get; set; } = "Price";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPriceNote))]
    public partial string PriceNote { get; set; } = string.Empty;

    public bool HasPriceNote => PriceNote.Length > 0;

    [ObservableProperty]
    public partial string StockTitle { get; set; } = "Stock at this branch";

    /// <summary>"In other services: Store 36 PC".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStockOthers))]
    public partial string StockOthers { get; set; } = string.Empty;

    public bool HasStockOthers => StockOthers.Length > 0;

    /// <summary>There is another service to move some to.</summary>
    [ObservableProperty]
    public partial bool CanMove { get; set; }

    public string FirstPriceText => AsksAreas ? "Price for all branches (optional). The other services use it until you set theirs." : "Price for all branches (optional)";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBreaksNote))]
    public partial string BreaksNote { get; set; } = string.Empty;

    public bool HasBreaksNote => BreaksNote.Length > 0;

    /// <summary>The product's businesses as saved, or where a new product goes.</summary>
    private BusinessArea _areas;

    /// <summary>A new product opened from no business follows its type until the user picks a business.</summary>
    private bool _areasFollowType;
    private bool _showingAreas;

    public ObservableCollection<Option> Types { get; } = new(TypeOptions);

    public ObservableCollection<Option> AllUnits { get; } = [];

    public ObservableCollection<Option> TaxCategories { get; } = [];

    public ObservableCollection<Option> Categories { get; } = [];

    public ObservableCollection<Option> Brands { get; } = [];

    /// <summary>Units the product already has (for barcodes and prices).</summary>
    public ObservableCollection<Option> ProductUnits { get; } = [];

    public ObservableCollection<ProductUnitRow> UnitRows { get; } = [];

    public ObservableCollection<ProductBarcodeRow> BarcodeRows { get; } = [];

    /// <summary>Up to five quantity price breaks of <see cref="BreakUnit"/>.</summary>
    public ObservableCollection<PriceBreakRow> BreakRows { get; } = [new(), new(), new(), new(), new()];

    [ObservableProperty]
    public partial Option? BreakUnit { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPhoto))]
    public partial string? PhotoPath { get; set; }

    public bool HasPhoto => PhotoPath is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNew), nameof(IsExisting), nameof(Heading))]
    public partial Guid? ProductId { get; set; }

    public bool IsNew => ProductId is null;

    public bool IsExisting => ProductId is not null;

    public string Heading => IsNew ? "Add product" : Name;

    public string SubHeading => $"SKU {Sku}" + (IsActive ? string.Empty : " · INACTIVE, not for sale");

    /// <summary>The service the page was opened from; its example is in the empty name box.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameExample))]
    public partial BusinessArea? Area { get; set; }

    public string NameExample => ServiceMenu.Example(Area, TypeOf(SelectedType) == ProductType.Menu);

    // ---- Change price and Add stock, on top of the page (docs/SPRINT-25.md) -------------------------------------------

    /// <summary>The price people look for: of the base unit, or of the first unit that has one.</summary>
    [ObservableProperty]
    public partial string PriceText { get; set; } = string.Empty;

    /// <summary>The prices of the other units, one per line.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOtherPrices))]
    public partial string OtherPrices { get; set; } = string.Empty;

    public bool HasOtherPrices => OtherPrices.Length > 0;

    [ObservableProperty]
    public partial bool IsPricing { get; set; }

    /// <summary>Only one of the two boxes is open, so the button to save is never far.</summary>
    [RelayCommand]
    private void ChangePrice()
    {
        IsPricing = !IsPricing;
        IsAdding = false;
    }

    [ObservableProperty]
    public partial bool IsAdding { get; set; }

    [ObservableProperty]
    public partial bool CanReceive { get; set; }

    [ObservableProperty]
    public partial bool CanAdjust { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddCostLabel))]
    public partial Option? AddUnit { get; set; }

    public string AddCostLabel => $"What one {AddUnit?.Title ?? "unit"} costs you (blank = same as now)";

    [ObservableProperty]
    public partial string AddQuantity { get; set; } = string.Empty;

    /// <summary>Blank keeps the cost it has now.</summary>
    [ObservableProperty]
    public partial string AddCost { get; set; } = string.Empty;

    /// <summary>The expiration date on the pack; blank when there is none.</summary>
    [ObservableProperty]
    public partial string AddExpires { get; set; } = string.Empty;

    /// <summary>Goods with serial numbers don't expire.</summary>
    public bool AddHasDate => !ShowGadget;

    public SerialBox AddSerials { get; } = new();

    [RelayCommand]
    private void OpenAddStock()
    {
        OnPropertyChanged(nameof(AddHasDate));
        IsAdding = !IsAdding;
        IsPricing = false;
        if (IsAdding && ShowGadget && SerialKindIndex > 0)
        {
            AddSerials.Changed -= OnAddSerialsChanged;
            AddSerials.Changed += OnAddSerialsChanged;
            AddSerials.Open((SerialTracking)SerialKindIndex);
        }
        else
        {
            AddSerials.Close();
        }
    }

    /// <summary>One scan is one piece, so the quantity follows; it can still be typed higher when some are scanned later.</summary>
    private void OnAddSerialsChanged(object? sender, EventArgs e)
    {
        var pieces = AddSerials.Items.Count;
        if (!Numbers.TryParse(AddQuantity, out var now) || now < pieces || now == pieces + 1)
        {
            AddQuantity = pieces == 0 ? string.Empty : Numbers.Quantity(pieces);
        }
    }

    [RelayCommand]
    private async Task AddStockAsync()
    {
        if (ProductId is not { } id || AddUnit is not { } unit)
        {
            return;
        }

        if (!Numbers.TryParse(AddQuantity, out var quantity) || quantity <= 0)
        {
            ErrorMessage = "Type how many you are adding.";
            return;
        }

        decimal? cost = null;
        if (!string.IsNullOrWhiteSpace(AddCost))
        {
            if (!Numbers.TryParse(AddCost, out var typed) || typed < 0)
            {
                ErrorMessage = $"Type the cost of one {unit.Title} as a number, or leave it blank.";
                return;
            }

            cost = typed;
        }

        var serials = AddSerials.IsOn ? AddSerials.Texts : null;
        var saved = await RunAsync((sp, approvalId) => sp.GetRequiredService<InventoryHandler>()
            .AddStockAsync(new AddStockCommand(id, unit.Id, quantity, cost, serials, approvalId, _service,
                AddHasDate ? ExpiryText.Read(AddExpires) : null)));
        if (saved is null)
        {
            return;
        }

        AddQuantity = AddCost = AddExpires = string.Empty;
        AddSerials.Close();
        IsAdding = false;
        await LoadStockAsync();
        Notify.Show(NoticeKind.Success, $"Added {Numbers.Quantity(quantity)} {unit.Title}. Now {StockText}. Saved as {saved.Number}.", Name);
    }

    [RelayCommand]
    private Task CorrectStockAsync() => ProductId is { } id
        ? navigator.GoToAsync(Routes.StockDocument, AreaQuery.With(_service, (Routes.TypeParameter, UniversalPOS.Domain.Inventory.StockDocumentType.Adjustment),
            (Routes.ProductParameter, id)))
        : Task.CompletedTask;

    // ---- Sold out, sizes and recipe of a menu item --------------------------------------------------------------------

    [ObservableProperty]
    public partial bool IsMenuItem { get; set; }

    [ObservableProperty]
    public partial bool IsAvailable { get; set; } = true;

    [ObservableProperty]
    public partial bool HasRecipes { get; set; }

    [ObservableProperty]
    public partial bool HasSizes { get; set; }

    [RelayCommand]
    private async Task ToggleAvailableAsync()
    {
        if (ProductId is not { } id)
        {
            return;
        }

        var available = !IsAvailable;
        if (await RunAsync((sp, approvalId) => (Task)sp.GetRequiredService<FoodHandler>().SetAvailabilityAsync(new SetMenuAvailabilityCommand([id], available, approvalId))))
        {
            IsAvailable = available;
            Notify.Show(NoticeKind.Success, available ? $"{Name} is available." : $"{Name} is sold out.");
        }
    }

    [RelayCommand]
    private Task RecipeAsync() => ProductId is { } id && SelectedBaseUnit is { } unit
        ? navigator.GoToAsync(Routes.RecipeEdit, new Dictionary<string, object> { [Routes.IdParameter] = id, [Routes.UnitParameter] = unit.Id })
        : Task.CompletedTask;

    [RelayCommand]
    private Task SizesAsync() => navigator.GoToAsync(Routes.ItemSizes);

    private async Task LoadMenuItemAsync()
    {
        IsMenuItem = ProductId is not null && TypeOf(SelectedType) == ProductType.Menu;
        if (!IsMenuItem)
        {
            return;
        }

        var (id, sku) = (ProductId, Sku);
        var (menu, _) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<FoodHandler>().ListMenuAsync(sku));
        IsAvailable = menu?.FirstOrDefault(m => m.ProductId == id)?.Available != false;
        var modules = AppChrome.Current?.Modules;
        HasRecipes = CanManage && modules?.Recipes == true;
        HasSizes = CanSetPrices && modules?.FastFood == true;
    }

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
    [NotifyPropertyChangedFor(nameof(PackHoldsHint))]
    public partial Option? SelectedBaseUnit { get; set; }

    /// <summary>A unit's title here is "KG — Kilogram"; the code alone fits the box.</summary>
    public string PackHoldsHint => $"holds how many {SelectedBaseUnit?.Title.Split(' ')[0] ?? "base units"}";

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

    /// <summary>SC/PWD 20% + VAT exemption applies (medicine, restaurant food, etc.).</summary>
    [ObservableProperty]
    public partial bool ScPwdQualified { get; set; }

    /// <summary>Basic necessity / prime commodity: SC/PWD 5% discount with the weekly cap.</summary>
    [ObservableProperty]
    public partial bool Bnpc { get; set; }

    [ObservableProperty]
    public partial bool Returnable { get; set; } = true;

    [ObservableProperty]
    public partial DateTime? PriceDate { get; set; }

    /// <summary>The product's label (saved products with a barcode or SKU).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLabel))]
    public partial ProductLabel? Label { get; set; }

    public bool HasLabel => Label is not null;

    [ObservableProperty]
    public partial ImageSource? LabelBarcodeImage { get; set; }

    [ObservableProperty]
    public partial ImageSource? LabelQrImage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LabelHasNoCode))]
    public partial bool LabelHasCode { get; set; }

    public bool LabelHasNoCode => !LabelHasCode;

    /// <summary>Label shows: barcode (default), QR code or both. Remembered on this device.</summary>
    public ObservableCollection<string> LabelStyles { get; } = ["Barcode", "QR code", "Barcode and QR code"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLabelBars), nameof(ShowLabelQr))]
    public partial string? SelectedLabelStyle { get; set; }

    private LabelCodeStyle CurrentLabelStyle => (LabelCodeStyle)Math.Max(0, LabelStyles.IndexOf(SelectedLabelStyle ?? LabelStyles[0]));

    public bool ShowLabelBars => LabelHasCode && CurrentLabelStyle != LabelCodeStyle.QrCode;

    public bool ShowLabelQr => LabelHasCode && CurrentLabelStyle != LabelCodeStyle.Barcode;

    partial void OnSelectedLabelStyleChanged(string? value)
    {
        var settings = printerSettings.Get();
        if (settings.LabelStyle != CurrentLabelStyle)
        {
            printerSettings.Save(settings with { LabelStyle = CurrentLabelStyle });
        }
    }

    partial void OnLabelHasCodeChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowLabelBars));
        OnPropertyChanged(nameof(ShowLabelQr));
    }

    partial void OnNameChanged(string value)
    {
        if (_receiptNameEdited)
        {
            return;
        }

        _settingReceiptName = true;
        ReceiptName = ShortName(value);
        _settingReceiptName = false;
    }

    partial void OnReceiptNameChanged(string value)
    {
        if (!_settingReceiptName)
        {
            _receiptNameEdited = !string.Equals(value, ShortName(Name), StringComparison.Ordinal);
        }
    }

    private static string ShortName(string name)
    {
        var n = name.Trim();
        return n.Length <= Product.ReceiptNameMaxLength ? n : n[..Product.ReceiptNameMaxLength].TrimEnd();
    }

    public async Task LoadAsync(Guid? productId, string? barcode, BusinessArea? area = null, ProductType? type = null, bool addStock = false)
    {
        Area = area;
        ProductId = productId;
        ListAreas();
        CanManage = session.Current?.Has(Permissions.CatalogManage) == true;
        CanSetPrices = session.Current?.Has(Permissions.PricesManage) == true || CanManage;
        CanReceive = session.Current?.Has(Permissions.InventoryReceive) == true;
        CanAdjust = session.Current?.Has(Permissions.InventoryAdjust) == true;
        PriceDate = DateTime.Today.AddDays(1);
        var data = await RunAsync(async (sp, _) =>
        {
            var setup = sp.GetRequiredService<CatalogSetupHandler>();
            var units = await setup.ListUnitsAsync();
            var taxes = await setup.ListTaxCategoriesAsync();
            var categories = await setup.ListCategoriesAsync();
            var brands = await setup.ListBrandsAsync();
            var details = productId is { } id ? await sp.GetRequiredService<ProductLookup>().GetDetailsAsync(id, service: area) : null;

            // A form of one service offers its own categories and brands; what the product already has stays.
            if (AsksAreas && area is { } service)
            {
                var lists = sp.GetRequiredService<ItemCategories>();
                var here = (await lists.OfServiceAsync(service, all: true)).Select(c => c.Id).ToHashSet();
                var used = await lists.BrandsOfAsync(service);
                categories = [.. categories.Where(c => here.Contains(c.Id) || c.Id == details?.CategoryId)];
                brands = [.. brands.Where(b => used.Contains(b.Id) || b.Id == details?.BrandId)];
            }

            return (units, taxes, categories, brands, details);
        });
        if (data.units is null || data.taxes is null || data.categories is null || data.brands is null)
        {
            return;
        }

        var d = data.details;
        Replace(AllUnits, data.units.Where(u => (u.IsActive && !u.IsSize) || u.Id == d?.BaseUnitId)
            .Select(u => new Option(u.Id, $"{u.Code} — {u.Name}")));
        Replace(TaxCategories, data.taxes.Select(t => new Option(t.Id, t.CurrentRate > 0 ? $"{t.Name} ({t.CurrentRate:P0})" : t.Name)));
        Replace(Categories, [Option.None("Select category"), .. data.categories.Where(c => c.IsActive || c.Id == d?.CategoryId).Select(c => new Option(c.Id, c.Path))]);
        Replace(Brands, [Option.None("Select brand"), .. data.brands.Where(b => b.IsActive || b.Id == d?.BrandId).Select(b => new Option(b.Id, b.Name))]);

        // Dishes are for the food services: no brand and no wholesale prices there, and no menu items elsewhere.
        var food = Only is BusinessArea.Carinderia or BusinessArea.FastFood;
        AsksBrand = !food || d?.BrandId is not null;
        AsksWholesale = !IsNew && (!food || d?.Type != ProductType.Menu);
        Replace(Types, TypeOptions.Where(t => food || Only is null || TypeOf(t) != ProductType.Menu || d?.Type == ProductType.Menu || type == ProductType.Menu));

        if (d is null)
        {
            var newType = type ?? ProductType.Stock;
            _areasFollowType = area is null;
            ShowAreas(area ?? Product.DefaultAreas(newType, SerialTracking.None));
            SelectedType = TypeOptions[(int)newType - 1];
            SelectedBaseUnit = (newType == ProductType.Menu ? AllUnits.FirstOrDefault(u => u.Title.StartsWith("ORDER ", StringComparison.Ordinal)) : null)
                               ?? AllUnits.FirstOrDefault(u => u.Title.StartsWith("PC ", StringComparison.Ordinal)) ?? AllUnits.FirstOrDefault();
            SelectedTax = TaxCategories.FirstOrDefault();
            SelectedCategory = Categories[0];
            SelectedBrand = Brands[0];
            _receiptNameEdited = false;
            if (CanManage)
            {
                // Suggestions only: the next SKU number and, without a scanned code, an in-store barcode. Both editable.
                var suggested = await RunAsync(async (sp, _) =>
                {
                    var handler = sp.GetRequiredService<ProductManagementHandler>();
                    return (sku: await handler.NextSkuAsync(), code: string.IsNullOrWhiteSpace(barcode) ? await handler.GenerateBarcodeAsync() : barcode);
                });
                Sku = suggested.sku ?? string.Empty;
                FirstBarcode = suggested.code ?? barcode ?? string.Empty;
            }
            else
            {
                FirstBarcode = barcode ?? string.Empty;
            }

            return;
        }

        Show(d);
        await LoadBreaksAsync();
        await LoadStockAsync();
        await LoadMenuItemAsync();
        if (addStock && HasStock && CanReceive)
        {
            OpenAddStock();
        }
    }

    /// <summary>A new category without leaving the form. A name that another service has already becomes one category for both.</summary>
    [RelayCommand]
    private async Task NewCategoryAsync()
    {
        if ((await navigator.PromptAsync("New category", "Type the name of the category.", "Add", 100))?.Trim() is not { Length: > 0 } name)
        {
            return;
        }

        var area = Area;
        var id = await RunAsync(async (sp, approvalId) =>
        {
            var setup = sp.GetRequiredService<CatalogSetupHandler>();
            var known = (await setup.ListCategoriesAsync()).FirstOrDefault(c => c.IsActive && c.ParentId is null && string.Equals(c.Name, name, StringComparison.CurrentCultureIgnoreCase));
            return known?.Id ?? await setup.SaveCategoryAsync(new SaveCategoryCommand(null, name, null, approvalId, area));
        });
        if (id != Guid.Empty)
        {
            SelectedCategory = Offer(Categories, id, name);
        }
    }

    [RelayCommand]
    private async Task NewBrandAsync()
    {
        if ((await navigator.PromptAsync("New brand", "Type the name of the brand.", "Add", 100))?.Trim() is not { Length: > 0 } name)
        {
            return;
        }

        var id = await RunAsync(async (sp, approvalId) =>
        {
            var setup = sp.GetRequiredService<CatalogSetupHandler>();
            var known = (await setup.ListBrandsAsync()).FirstOrDefault(b => b.IsActive && string.Equals(b.Name, name, StringComparison.CurrentCultureIgnoreCase));
            return known?.Id ?? await setup.SaveBrandAsync(new SaveBrandCommand(null, name, approvalId));
        });
        if (id != Guid.Empty)
        {
            SelectedBrand = Offer(Brands, id, name);
        }
    }

    private static Option Offer(ObservableCollection<Option> list, Guid id, string name)
    {
        if (list.FirstOrDefault(o => o.Id == id) is not { } option)
        {
            list.Add(option = new Option(id, name));
        }

        return option;
    }

    private void Show(ProductDetails d)
    {
        Sku = d.Sku;
        _areasFollowType = false;
        _service = d.Service;
        var several = AsksAreas;
        PriceTitle = several ? $"Price in {BusinessAreas.Title(d.Service)}" : "Price";
        PriceNote = several && d.OwnPrice ? "Changing it here changes it only here. The other services keep their price."
            : several && BusinessAreas.Each(d.Areas).Skip(1).Any() ? "Every service that uses it starts with this price." : string.Empty;
        StockTitle = several ? $"Stock in {BusinessAreas.Title(d.Service)}" : "Stock at this branch";
        BreaksNote = several && ServiceRules.Home(d.Areas) is var home && home != d.Service
            ? $"These belong to {BusinessAreas.Title(home)}. {BusinessAreas.Title(d.Service)} uses them only while it has no price of its own." : string.Empty;
        CanMove = several && session.Current?.Has(Permissions.InventoryTransfer) == true;
        ListAreas();
        ShowAreas(d.Areas);
        _receiptNameEdited = true;
        Name = d.Name;
        ReceiptName = d.ReceiptName;
        _receiptNameEdited = !string.Equals(d.ReceiptName, ShortName(d.Name), StringComparison.Ordinal);
        ShowLabel(ProductLabels.From(d));
        SelectedType = TypeOptions[(int)d.Type - 1];
        SelectedBaseUnit = AllUnits.FirstOrDefault(u => u.Id == d.BaseUnitId);
        SelectedTax = TaxCategories.FirstOrDefault(t => t.Id == d.TaxCategoryId);
        SelectedCategory = Categories.FirstOrDefault(c => c.Id == (d.CategoryId ?? Guid.Empty)) ?? Categories[0];
        SelectedBrand = Brands.FirstOrDefault(b => b.Id == (d.BrandId ?? Guid.Empty)) ?? Brands[0];
        AllowPriceOverride = d.AllowPriceOverride;
        ScPwdQualified = d.ScPwdQualified;
        Bnpc = d.Bnpc;
        Returnable = d.Returnable;
        SerialKindIndex = (int)d.SerialTracking;
        Specs = d.Specs ?? string.Empty;
        Warranty.Show(d.Warranty);
        ShowGadget = AppChrome.Current?.Modules.Gadgets == true && d.AsksGadgetDetails;
        IsActive = d.IsActive;
        PhotoPath = photos.PathFor(d.ImageFile);

        var baseCode = d.Units.FirstOrDefault(u => u.IsBase)?.UnitCode ?? string.Empty;
        Replace(UnitRows, d.Units.Select(u => new ProductUnitRow(
            u.UnitId,
            u.IsBase ? $"{u.UnitCode} (base unit)" : PackSizes.SaysSize(u.UnitCode) ? u.UnitCode : $"{u.UnitCode} = {Numbers.Quantity(u.QuantityInBase)} {baseCode}",
            PriceLine(u),
            u.Scheduled.Count == 0
                ? null
                : string.Join("\n", u.Scheduled.Select(s =>
                    $"From {s.EffectiveFrom.ToLocalTime():MMM d, yyyy h:mm tt}: {(s.Amount is null ? "back to the all-branches price" : Numbers.Money(s.Amount))}"
                    + (s.StoreList ? " (this branch)" : string.Empty))),
            u.IsBase)));
        Replace(BarcodeRows, d.Barcodes.Select(b => new ProductBarcodeRow(b.Code, b.UnitCode)));
        Replace(ProductUnits, d.Units.Select(u => new Option(u.UnitId, u.UnitCode)));
        BarcodeUnit = ProductUnits.FirstOrDefault(u => u.Id == BarcodeUnit?.Id) ?? ProductUnits.FirstOrDefault();
        PriceUnit = ProductUnits.FirstOrDefault(u => u.Id == PriceUnit?.Id) ?? ProductUnits.FirstOrDefault();
        BreakUnit = ProductUnits.FirstOrDefault(u => u.Id == BreakUnit?.Id) ?? ProductUnits.LastOrDefault();
        AddUnit = ProductUnits.FirstOrDefault(u => u.Id == AddUnit?.Id) ?? ProductUnits.FirstOrDefault(u => u.Id == d.BaseUnitId) ?? ProductUnits.FirstOrDefault();
        var main = d.Units.FirstOrDefault(u => u.IsBase && u.Price is not null) ?? d.Units.FirstOrDefault(u => u.Price is not null);
        PriceText = main is null ? "No price yet" : $"{Numbers.Money(main.Price)} / {main.UnitCode}";
        OtherPrices = string.Join("\n", d.Units.Where(u => u != main && u.Price is not null).Select(u => $"{Numbers.Money(u.Price)} / {u.UnitCode}"));
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(SubHeading));
        PackUnit = null;
        PackQuantity = NewBarcode = NewPrice = string.Empty;
    }

    private static ProductType TypeOf(Option? option) => (ProductType)(Array.IndexOf(TypeOptions, option ?? TypeOptions[0]) + 1);

    partial void OnSelectedTypeChanged(Option? value)
    {
        OnPropertyChanged(nameof(NameExample));
        if (IsNew && _areasFollowType)
        {
            ShowAreas(Product.DefaultAreas(TypeOf(value), SerialTracking.None));
        }
    }

    private void ListAreas()
    {
        var hubs = (AppChrome.Current?.Businesses ?? []).Where(h => !AsksOthers || h.Area != Area).ToList();
        if (!Areas.Select(a => a.Area).SequenceEqual(hubs.Select(h => h.Area)))
        {
            Areas.Clear();
            foreach (var hub in hubs)
            {
                var choice = new AreaChoice(hub);
                choice.PropertyChanged += (_, _) => _areasFollowType &= _showingAreas;
                Areas.Add(choice);
            }
        }

        OnPropertyChanged(nameof(AsksAreas));
        OnPropertyChanged(nameof(AreasText));
        OnPropertyChanged(nameof(FirstPriceText));
    }

    private void ShowAreas(BusinessArea areas)
    {
        _areas = areas;
        _showingAreas = true;
        foreach (var choice in Areas)
        {
            choice.IsOn = (areas & choice.Area) != 0;
        }

        _showingAreas = false;
    }

    /// <summary>What the switches say. A business that is off now keeps its products for when it is on again.</summary>
    private BusinessArea ChosenAreas()
    {
        if (!AsksAreas)
        {
            return _areas;
        }

        var shown = Areas.Aggregate(BusinessArea.None, (all, c) => all | c.Area);
        var chosen = Areas.Where(c => c.IsOn).Aggregate(BusinessArea.None, (all, c) => all | c.Area);
        return chosen == BusinessArea.None && !AsksOthers ? BusinessArea.None : chosen | (_areas & ~shown);
    }

    private static string PriceLine(ProductUnitDetails u)
    {
        if (u.StorePrice is not null)
        {
            return $"{Numbers.Money(u.StorePrice)} at this branch (all branches: {Numbers.Money(u.DefaultPrice)})";
        }

        return Numbers.Money(u.DefaultPrice);
    }

    private async Task ReloadAsync()
    {
        if (ProductId is not { } id)
        {
            return;
        }

        var d = await RunAsync((sp, _) => sp.GetRequiredService<ProductLookup>().GetDetailsAsync(id, service: Area));
        if (d is not null)
        {
            Show(d);
            await LoadBreaksAsync();
            await LoadStockAsync();
            await LoadMenuItemAsync();
        }
    }

    /// <summary>"Stock on hand: 3 SACK + 12 KG" at this store, for users who may see inventory and stock items only.</summary>
    private async Task LoadStockAsync()
    {
        if (ProductId is not { } id || session.Current?.Has(Permissions.InventoryView) != true)
        {
            HasStock = false;
            return;
        }

        var (service, several) = (_service, AsksAreas);
        var found = await RunAsync(async (sp, _) =>
        {
            var queries = sp.GetRequiredService<UniversalPOS.Application.Inventory.InventoryQueries>();
            var here = (await queries.OnHandAsync([id], area: service)).GetValueOrDefault(id);
            return here is null ? null : new StockFound(here, several ? (await queries.GetProductStockAsync(id, 1, area: service)).OtherServices : null);
        });
        if (found?.Here is { } onHand)
        {
            StockOthers = found.Others is { } others ? $"In other services: {others}" : string.Empty;
            StockText = onHand.OnHandText;
            StockStatusText = onHand.Status switch
            {
                UniversalPOS.Domain.Inventory.StockStatus.Out => "Out of stock",
                UniversalPOS.Domain.Inventory.StockStatus.Low => "Low stock",
                _ => "In stock",
            };
            StockIsLow = onHand.Status != UniversalPOS.Domain.Inventory.StockStatus.InStock;
            HasStock = true;
        }
        else
        {
            HasStock = false;
        }
    }

    private sealed record StockFound(UniversalPOS.Application.Inventory.OnHandSummary Here, string? Others);

    [ObservableProperty]
    public partial bool HasStock { get; set; }

    [ObservableProperty]
    public partial string StockText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StockStatusText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool StockIsLow { get; set; }

    [RelayCommand]
    private Task OpenStockAsync() => ProductId is { } id
        ? navigator.GoToAsync(Routes.StockItem, AreaQuery.With(_service, (Routes.IdParameter, id)))
        : Task.CompletedTask;

    [RelayCommand]
    private Task MoveStockAsync() => ProductId is { } id
        ? navigator.GoToAsync(Routes.ServiceMove, AreaQuery.With(_service, (Routes.ProductParameter, id)))
        : Task.CompletedTask;

    private async Task LoadBreaksAsync()
    {
        if (ProductId is not { } id)
        {
            return;
        }

        var (breaks, _) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<ProductSalesSetupHandler>().GetPriceBreaksAsync(id));
        _breaks = breaks ?? [];
        FillBreaks();
    }

    partial void OnBreakUnitChanged(Option? value) => FillBreaks();

    /// <summary>The unit is sold in bundles: exactly this many at one price, the rest at the normal price (docs/SPRINT-50.md).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BreaksHelp))]
    public partial bool BreaksAreBundles { get; set; }

    private bool _fillingBreaks;

    public string BreaksHelp => BreaksAreBundles
        ? "Type the price of the whole bundle, e.g. 25 KG for 1,020. Anything extra is at the normal price: 26 KG = 1,020 + 1 KG. Leave rows empty to remove."
        : "From this quantity of the unit, the till uses this price (e.g. 10 SACK and up at 1,150). Leave rows empty to remove.";

    partial void OnBreaksAreBundlesChanged(bool value)
    {
        foreach (var row in BreakRows)
        {
            row.Bundle = value;

            // A price that was for each becomes the price of all together, and the other way round, so a filled row keeps its meaning.
            if (!_fillingBreaks && Numbers.TryParse(row.Quantity, out var qty) && qty > 0 && Numbers.TryParse(row.Price, out var price))
            {
                row.Price = (value ? price * qty : price / qty).ToString("0.00##", System.Globalization.CultureInfo.CurrentCulture);
            }
        }
    }

    private void FillBreaks()
    {
        var current = _breaks.FirstOrDefault(b => b.UnitId == BreakUnit?.Id)?.Breaks ?? [];
        _fillingBreaks = true;
        BreaksAreBundles = current.Any(b => b.Bundle);
        _fillingBreaks = false;
        for (var i = 0; i < BreakRows.Count; i++)
        {
            BreakRows[i].Quantity = i < current.Count ? Numbers.Quantity(current[i].MinQuantity) : string.Empty;
            BreakRows[i].Price = i < current.Count ? current[i].Price.ToString("0.00", System.Globalization.CultureInfo.CurrentCulture) : string.Empty;
        }
    }

    /// <summary>Saves the wholesale price breaks of the chosen unit (empty rows are removed breaks).</summary>
    [RelayCommand]
    private async Task SaveBreaksAsync()
    {
        if (ProductId is not { } id || BreakUnit is not { } unit)
        {
            return;
        }

        var list = new List<PriceBreakInput>();
        foreach (var row in BreakRows)
        {
            if (string.IsNullOrWhiteSpace(row.Quantity) && string.IsNullOrWhiteSpace(row.Price))
            {
                continue;
            }

            if (!Numbers.TryParse(row.Quantity, out var qty) || !Numbers.TryParse(row.Price, out var price))
            {
                ErrorMessage = "Each row needs a quantity and a price.";
                return;
            }

            list.Add(new PriceBreakInput(qty, price, BreaksAreBundles));
        }

        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<ProductSalesSetupHandler>().SetPriceBreaksAsync(
                new SetPriceBreaksCommand(id, unit.Id, list, approvalId))))
        {
            await LoadBreaksAsync();
            Notify.Show(NoticeKind.Success, list.Count == 0 ? $"Wholesale and bundle prices for {unit.Title} removed."
                : BreaksAreBundles ? "Saved: " + string.Join(", ", list.Select(b => $"{Numbers.Quantity(b.MinQuantity)} for {Numbers.Money(b.Price)}")) + "."
                : $"Wholesale prices for {unit.Title} saved.");
        }
    }

    [RelayCommand]
    private async Task ChoosePhotoAsync()
    {
        if (ProductId is not { } id)
        {
            return;
        }

        const string camera = "Take a photo";
        const string file = "Choose a picture file";
        var source = photos.CanTakePhoto ? await navigator.ChooseAsync("Product photo", [camera, file]) : file;
        if (source is not (camera or file))
        {
            return;
        }

        var name = await RunAsync((sp, _) => source == camera ? photos.TakeAndSaveAsync() : photos.PickAndSaveAsync());
        if (name is null)
        {
            return;
        }

        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<ProductSalesSetupHandler>().SetImageAsync(
                new SetProductImageCommand(id, name, approvalId))))
        {
            PhotoPath = photos.PathFor(name);
        }
    }

    [RelayCommand]
    private async Task RemovePhotoAsync()
    {
        if (ProductId is not { } id)
        {
            return;
        }

        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<ProductSalesSetupHandler>().SetImageAsync(
                new SetProductImageCommand(id, null, approvalId))))
        {
            PhotoPath = null;
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var type = TypeOf(SelectedType);
        var areas = ChosenAreas();
        if (areas == BusinessArea.None)
        {
            ErrorMessage = "Choose at least one service that uses this product.";
            return;
        }

        var tax = SelectedTax?.Id ?? Guid.Empty;
        var category = SelectedCategory?.IdOrNull;
        var brand = SelectedBrand?.IdOrNull;
        var receipt = string.IsNullOrWhiteSpace(ReceiptName) ? null : ReceiptName;
        if (ProductId is { } id)
        {
            if (await RunAsync((sp, approvalId) => sp.GetRequiredService<ProductManagementHandler>().UpdateAsync(
                    new UpdateProductCommand(id, Name, receipt, type, tax, category, brand, AllowPriceOverride, approvalId, AsksAreas ? areas : null))))
            {
                await ReloadAsync();
                Notify.Show(NoticeKind.Success, $"{Name} was updated.", "Product saved");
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
            new CreateProductCommand(Sku, Name, receipt, type, baseUnit, tax, category, brand, AllowPriceOverride, barcode, price, approvalId, areas)));
        if (newId != Guid.Empty)
        {
            ProductId = newId;
            await ReloadAsync();
            Notify.Show(NoticeKind.Success, "You can now add pack sizes, more barcodes and prices.", "Product added");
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

    // ---- Computers and gadgets (docs/SPRINT-14.md §1 and §2) -----------------------------------------------------------

    [ObservableProperty]
    public partial bool ShowGadget { get; set; }

    /// <summary>In the order of <see cref="SerialTracking"/>.</summary>
    public IReadOnlyList<string> SerialKinds { get; } =
        ["No serial numbers", "Serial number per unit", "Phone or tablet with one IMEI", "Phone with two IMEIs"];

    [ObservableProperty]
    public partial int SerialKindIndex { get; set; }

    [ObservableProperty]
    public partial string Specs { get; set; } = string.Empty;

    /// <summary>Blank = the warranty of the category.</summary>
    public WarrantyEntry Warranty { get; } = new();

    [RelayCommand]
    private async Task SaveGadgetAsync()
    {
        if (ProductId is not { } id)
        {
            return;
        }

        if (!Warranty.TryRead(out var days, out var months, out var by))
        {
            ErrorMessage = "Type the warranty days and months as whole numbers, or leave them blank.";
            return;
        }

        var command = new SetProductGadgetCommand(id, (SerialTracking)Math.Max(0, SerialKindIndex), Specs, days, months, by);
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<ProductManagementHandler>().SetGadgetAsync(command with { ApprovalId = approvalId })))
        {
            Notify.Show(NoticeKind.Success, "Serial numbers, specs and warranty saved.");
        }
    }

    [RelayCommand]
    private async Task SaveComplianceFlagsAsync()
    {
        if (ProductId is not { } id)
        {
            return;
        }

        if (ScPwdQualified && Bnpc)
        {
            ErrorMessage = "Pick one: SC/PWD 20% item or basic necessity (5%), not both.";
            return;
        }

        var command = new SetProductComplianceFlagsCommand(id, ScPwdQualified, Bnpc, Returnable);
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<ProductManagementHandler>().SetComplianceFlagsAsync(
                command with { ApprovalId = approvalId })))
        {
            Notify.Show(NoticeKind.Success, "Discount and return settings saved.");
        }
    }

    private void ShowLabel(ProductLabel label)
    {
        SelectedLabelStyle ??= LabelStyles[(int)printerSettings.Get().LabelStyle is var i and >= 0 and <= 2 ? i : 0];
        Label = label;
        LabelHasCode = label.Code is not null;
        if (label.Code is not { } code)
        {
            LabelBarcodeImage = LabelQrImage = null;
            return;
        }

        try
        {
            var bars = UniversalPOS.App.Services.BarcodeImages.BarcodePng(code, label.Symbology);
            var qr = UniversalPOS.App.Services.BarcodeImages.QrPng(code);
            LabelBarcodeImage = ImageSource.FromStream(() => new MemoryStream(bars));
            LabelQrImage = ImageSource.FromStream(() => new MemoryStream(qr));
        }
        catch (ArgumentException ex)
        {
            // A code the symbology can't draw (e.g. non-ASCII): show the label without pictures.
            logger.LogWarning(ex, "Could not draw the barcode for the label");
            LabelBarcodeImage = LabelQrImage = null;
        }
    }

    [RelayCommand]
    private async Task PrintLabelAsync()
    {
        if (Label is not { } label)
        {
            return;
        }

        var settings = printerSettings.Get();
        if (!settings.CanPrint)
        {
            ErrorMessage = "No printer is set up on this device. Set one up in App settings › Receipt printer, or use Save as image.";
            return;
        }

        ErrorMessage = null;
        var error = await DocumentOutput.PrintAsync(printer, logger, ProductLabels.ToReceipt([label], settings.PaperWidth, CurrentLabelStyle), false);
        if (error is null)
        {
            Notify.Show(NoticeKind.Success, "Label sent to the printer.");
        }
        else
        {
            ErrorMessage = error;
        }
    }

    /// <summary>Saves the label picture that the page captured from the screen.</summary>
    public async Task SaveLabelImageAsync(Stream png)
    {
        ArgumentNullException.ThrowIfNull(png);
        if (Label is not { } label)
        {
            return;
        }

        try
        {
            var name = LabelFileName(label.Name, label.Sku);
            var saved = await files.SaveFileAsync(name, png);
            if (saved is not null)
            {
                ErrorMessage = null;
                InfoMessage = $"Label saved: {saved}";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Saving the label failed");
            ErrorMessage = "Could not save the picture: " + ex.Message;
        }
    }

    /// <summary>
    /// "Cola 330ml can.png": the product name with characters Windows and Android don't allow in file names removed,
    /// at most 80 characters; the SKU when nothing usable is left.
    /// </summary>
    internal static string LabelFileName(string productName, string sku)
    {
        var invalid = new HashSet<char>(System.IO.Path.GetInvalidFileNameChars()) { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };
        var cleaned = new string(productName.Select(c => invalid.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray());
        cleaned = string.Join(' ', cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim('.', ' ');
        if (cleaned.Length > 80)
        {
            cleaned = cleaned[..80].TrimEnd('.', ' ');
        }

        return (cleaned.Length > 0 ? cleaned : "label-" + sku) + ".png";
    }

    public bool CanScanWithCamera => camera.IsSupported;

    /// <summary>Reads the maker's barcode with the camera into the barcode box (new product) or the add-barcode box.</summary>
    [RelayCommand]
    private async Task CameraScanBarcodeAsync()
    {
        var code = await ScanWithCameraAsync(camera, "Scan the product's barcode");
        if (code is null)
        {
            return;
        }

        if (IsNew)
        {
            FirstBarcode = code;
        }
        else
        {
            NewBarcode = code;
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
                new SetPriceCommand(id, unit.Id, amount, from, forStore, approvalId, _service))) != Guid.Empty)
        {
            IsPricing = false;
            await ReloadAsync();
            Notify.Show(NoticeKind.Success, from is null ? "Price saved." : $"Price scheduled from {PriceDate:MMM d, yyyy}.");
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

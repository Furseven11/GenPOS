using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>One item of the product list; a dish also has its "sold out" switch.</summary>
public sealed partial class ProductRow(ProductListItem item, string detail, bool? available = null) : ObservableObject
{
    public Guid Id { get; } = item.Id;

    public string Title { get; } = item.Name;

    public string Detail { get; } = detail;

    public string PriceText { get; } = item.Price is { } p ? Numbers.Money(p) : "No price";

    public bool IsDish { get; } = available is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial bool Available { get; set; } = available != false;

    public string StatusText => Available ? "Available" : "SOLD OUT";

    /// <summary>Set while the switch is being put back after a refused change, so it does not save again.</summary>
    internal bool Quiet { get; set; }
}

/// <summary>Product list: search by name or SKU, or scan a barcode to open the product.</summary>
public sealed partial class ProductsViewModel(CommandRunner runner, INavigator navigator, ICurrentSession session,
    UniversalPOS.App.Hardware.IPrinterSettingsStore printerSettings, UniversalPOS.Application.Abstractions.Hardware.IReceiptPrinterService printer,
    Microsoft.Extensions.Logging.ILogger<ProductsViewModel> logger) : PageViewModel(runner)
{
    /// <summary>Most labels printed in one go, so a mistaken tap can't empty a paper roll.</summary>
    private const int MaxLabels = 50;

    public ObservableCollection<ProductRow> Products { get; } = [];

    /// <summary>What the search also found in the other services, so nobody has to know where an item was put.</summary>
    public ObservableCollection<ListRow> Elsewhere { get; } = [];

    [ObservableProperty]
    public partial bool HasElsewhere { get; set; }

    /// <summary>The categories this service uses.</summary>
    public CategoryFilter Categories => field ??= new(SearchAsync);

    /// <summary>The business this screen was opened for; null lists the whole store.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading), nameof(ShowHeading), nameof(IsFood), nameof(HasMeals))]
    public partial BusinessArea? Area { get; set; }

    /// <summary>Menu items only, or goods and supplies only.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading), nameof(AddText), nameof(IsMenu), nameof(IsSupplies))]
    public partial ProductKind Kind { get; set; }

    /// <summary>Lists the products <see cref="Area"/> does not have yet; a tap brings one in.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading), nameof(ShowHeading), nameof(IsFood), nameof(HasMeals), nameof(CanAdd), nameof(CanPrintLabels), nameof(Hint), nameof(HasHint))]
    public partial bool Picking { get; set; }

    public string Heading => Picking && Area is { } a ? $"Use in {BusinessAreas.Title(a)}" : AreaQuery.Heading(Area, Kind switch
    {
        ProductKind.MenuItems => "Menu items and prices",
        ProductKind.Goods when Area is BusinessArea.Carinderia or BusinessArea.FastFood => "Supplies",
        _ => "Products and prices",
    });

    /// <summary>Inside a service the top bar and the tabs already say where this is.</summary>
    public bool ShowHeading => Picking || Area is null;

    /// <summary>The food services list what they sell apart from what they use.</summary>
    public bool IsFood => !Picking && Area is (BusinessArea.Carinderia or BusinessArea.FastFood);

    public bool HasMeals => IsFood && Area == BusinessArea.FastFood;

    public bool IsMenu => Kind == ProductKind.MenuItems;

    public bool IsSupplies => Kind == ProductKind.Goods;

    /// <summary>Dishes were switched off: "All available again" for the start of the day.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSoldOut))]
    public partial int SoldOutCount { get; set; }

    public bool HasSoldOut => SoldOutCount > 0;

    public string AddText => Kind switch
    {
        ProductKind.MenuItems => "Add menu item",
        ProductKind.Goods => "Add supply",
        _ => "Add product",
    };

    public string? Hint => Picking ? "Tap a product to use it here too. It starts here with no stock: receive it here, or move some from the other service." : null;

    public bool HasHint => Hint is not null;

    public bool CanAdd => CanManage && !Picking;

    public bool CanPrintLabels => !Picking;

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowInactive { get; set; }

    [ObservableProperty]
    public partial ProductRow? SelectedProduct { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAdd))]
    public partial bool CanManage { get; set; }

    [ObservableProperty]
    public partial string ResultInfo { get; set; } = string.Empty;

    public Task LoadAsync()
    {
        CanManage = session.Current?.Has(Permissions.CatalogManage) == true;
        if (IsFood && Kind == ProductKind.Any)
        {
            Kind = ProductKind.MenuItems;
        }

        return ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        await Categories.LoadAsync(Runner, Picking ? null : Area, Kind);
        await SearchAsync();
    }

    [RelayCommand]
    private Task ShowKindAsync(ProductKind kind)
    {
        Kind = kind;
        return ReloadAsync();
    }

    [RelayCommand]
    private Task MealsAsync() => navigator.GoToAsync(Routes.Meals);

    partial void OnShowInactiveChanged(bool value) => _ = SearchAsync();

    [RelayCommand]
    private async Task SearchAsync()
    {
        SelectedProduct = null;
        var text = SearchText.Trim();
        var showInactive = ShowInactive;
        var (area, kind, picking, category, dishes) = (Area, Kind, Picking, Categories.SelectedId, IsFood && Kind == ProductKind.MenuItems);
        var showStock = session.Current?.Has(Permissions.InventoryView) == true;
        var result = await RunAsync(async (sp, _) =>
        {
            var lookup = sp.GetRequiredService<ProductLookup>();

            // A scanned barcode (scanners type the code and press Enter) opens the product straight away.
            var byBarcode = text.Length >= 6 && !text.Contains(' ', StringComparison.Ordinal)
                ? await lookup.FindByBarcodeAsync(text)
                : null;
            var list = byBarcode is null ? await lookup.SearchAsync(text, category, showInactive, 200,
                area: picking ? null : area, kind: kind, exceptArea: picking && area is { } a ? a : BusinessArea.None) : [];
            var stock = showStock && list.Count > 0
                ? await sp.GetRequiredService<UniversalPOS.Application.Inventory.InventoryQueries>().OnHandAsync(list.Select(p => p.Id).ToList(), area: picking ? null : area)
                : new Dictionary<Guid, UniversalPOS.Application.Inventory.OnHandSummary>();
            var elsewhere = byBarcode is null && area is { } own && !picking && text.Length > 0
                ? await lookup.SearchAsync(text, null, false, 20, exceptArea: own) : [];
            var menu = dishes && list.Count > 0
                ? (await sp.GetRequiredService<FoodHandler>().ListMenuAsync(area: area)).ToDictionary(m => m.ProductId, m => m.Available) : [];
            return (byBarcode, list, stock, elsewhere, menu);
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

        foreach (var old in Products)
        {
            old.PropertyChanged -= OnRowChanged;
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
            var row = new ProductRow(p, $"{p.Sku} · {p.UnitCode}{stock}{state}", result.menu.TryGetValue(p.Id, out var available) ? available : null);
            row.PropertyChanged += OnRowChanged;
            Products.Add(row);
        }

        SoldOutCount = Products.Count(p => !p.Available);
        Elsewhere.Clear();
        foreach (var p in result.elsewhere)
        {
            Elsewhere.Add(new ListRow(p.Id, p.Name, $"{string.Join(", ", BusinessAreas.Each(p.Areas).Select(BusinessAreas.Title))} · {p.Sku} · {Numbers.Money(p.Price)}"));
        }

        HasElsewhere = Elsewhere.Count > 0;

        ResultInfo = result.list.Count switch
        {
            0 when text.Length > 0 => HasElsewhere ? "Not in this service. See below." : "No product matches.",
            0 when category is not null => "Nothing in this category.",
            0 when picking => "Every product is already here.",
            0 => "Nothing here yet.",
            200 => "First 200 shown. Type a name or pick a category.",
            1 => "1 item",
            _ => $"{result.list.Count} items",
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
    private Task OpenElsewhereAsync(ListRow row) => navigator.GoToAsync(Routes.ProductEdit, new Dictionary<string, object> { [Routes.IdParameter] = row.Id });

    private async void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ProductRow.Available) || sender is not ProductRow row || row.Quiet)
        {
            return;
        }

        var available = row.Available;
        if (await RunAsync((sp, approvalId) => (Task)sp.GetRequiredService<FoodHandler>().SetAvailabilityAsync(new SetMenuAvailabilityCommand([row.Id], available, approvalId))))
        {
            Notify.Show(NoticeKind.Success, available ? $"{row.Title} is available." : $"{row.Title} is sold out.");
        }
        else
        {
            // Refused (no right, or approval cancelled): put the switch back.
            row.Quiet = true;
            row.Available = !available;
            row.Quiet = false;
        }

        SoldOutCount = Products.Count(p => !p.Available);
    }

    /// <summary>Start of the day: every dish on the list is available again.</summary>
    [RelayCommand]
    private async Task AllAvailableAsync()
    {
        var ids = Products.Where(p => !p.Available).Select(p => p.Id).ToList();
        if (ids.Count > 0
            && await navigator.ConfirmAsync("Sold out", $"Mark {(ids.Count == 1 ? "1 sold-out item" : $"all {ids.Count} sold-out items")} available again?")
            && await RunAsync((sp, approvalId) => sp.GetRequiredService<FoodHandler>().SetAvailabilityAsync(new SetMenuAvailabilityCommand(ids, true, approvalId))) > 0)
        {
            await SearchAsync();
            Notify.Show(NoticeKind.Success, "Everything is available.");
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
            ErrorMessage = "No printer is set up on this device. Set one up in App settings › Receipt printer.";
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
        var labels = await RunAsync((sp, _) => sp.GetRequiredService<ProductLookup>().LabelsAsync(ids, service: Area));
        if (labels is null)
        {
            return;
        }

        var error = await DocumentOutput.PrintAsync(printer, logger, ProductLabels.ToReceipt(labels, settings.PaperWidth, settings.LabelStyle), false);
        ErrorMessage = error;
        ResultInfo = error is null ? $"{labels.Count} label(s) sent to the printer." : ResultInfo;
    }
}

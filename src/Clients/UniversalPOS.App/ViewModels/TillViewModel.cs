using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Food.SelfOrdering;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Customers;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.App.ViewModels;

public enum TillPanel
{
    Tiles = 0,
    Payment = 1,
    Done = 2,
    Held = 3,

    /// <summary>Add-ons and set-meal choices of a tapped dish (Sprint 08e).</summary>
    AddOns = 4,

    /// <summary>Open orders on this device (Sprint 08e Step 2).</summary>
    Orders = 5,

    /// <summary>A kitchen ticket shown on screen (no kitchen printer, or it failed).</summary>
    Ticket = 6,

    /// <summary>Split bill: choose the items of the next bill (Sprint 08e Step 3).</summary>
    Split = 7,

    /// <summary>Size, meal and changes of an item on the fast order screen (docs/SPRINT-12.md §3).</summary>
    Choices = 8,

    /// <summary>Orders customers made on a kiosk, waiting to be paid (docs/SPRINT-19.md).</summary>
    Waiting = 9,
}

/// <summary>A product tile on the till.</summary>
public sealed record TileRow(TillTile Tile, string? ImagePath)
{
    public string Initials => string.Concat(Tile.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0])));

    public bool HasImage => ImagePath is not null;

    public string PriceText => Tile.HasSizes ? BoardPriceText : $"{Numbers.Money(Tile.Price)} / {Tile.UnitCode}";

    /// <summary>The menu board shows the price only; an item with sizes starts at its lowest one.</summary>
    public string BoardPriceText => Tile.Price is not { } p ? "No price yet" : Tile.HasSizes ? $"from {Numbers.Money(p)}" : Numbers.Money(p);

    public bool HasHint => Tile.BreakHint is not null;

    public bool HasStock => Tile.OnHandText is not null;

    public bool IsOk => HasStock && !Tile.IsLow;

    public bool IsLow => HasStock && Tile.IsLow;

    public bool SoldOut => Tile.SoldOut;

    public double TileOpacity => Tile.SoldOut ? 0.45 : 1.0;
}

public sealed partial class ChipRow(Guid? id, string title, bool isSelected) : ObservableObject
{
    public Guid? Id { get; } = id;

    public string Title { get; } = title;

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = isSelected;
}

/// <summary>One cart line as shown.</summary>
public sealed partial class CartLineRow(PricedLine line, bool isSelected, string? kitchenText = null) : ObservableObject
{
    public PricedLine Line { get; } = line;

    /// <summary>"Sent to kitchen 10:42" or "Not sent yet" on an open order (Sprint 08e Step 2).</summary>
    public string? KitchenText { get; } = kitchenText;

    public bool HasKitchenText => KitchenText is not null;

    public int Index => Line.Index;

    /// <summary>Add-ons and set-meal choices show indented under their dish.</summary>
    public string Title => Line.AddOnOf is null ? Line.ScreenName : "   + " + Line.ScreenName;

    public bool IsAddOn => Line.AddOnOf is not null;

    public string Initials => string.Concat(Line.ScreenName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpperInvariant(w[0])));

    public string Detail
    {
        get
        {
            var price = Line.Parts is { } parts
                ? UniversalPOS.Application.Sales.BundleWords.Of(parts, Line.UnitCode)
                : $"{Numbers.Quantity(Line.Quantity)} {Line.UnitCode} × {Numbers.Money(Line.UnitPrice)}";
            var source = Line.PriceSource switch
            {
                LinePriceSource.Break => " · wholesale",
                LinePriceSource.WholesaleAll => " · wholesale (all)",
                LinePriceSource.Agreed => " · agreed price",
                LinePriceSource.Override => $" · price changed from {Numbers.Money(Line.ListPrice)}",
                _ => string.Empty,
            };
            var amount = Line.Amount is { } a ? $" · {Numbers.Money(a)} worth" : string.Empty;
            var discount = Line.Discount > 0 ? $" · less {Numbers.Money(Line.Discount)}" : string.Empty;
            var special = Line.SpecialDiscount > 0
                ? $" · special discount {Numbers.Money(Line.SpecialDiscount)}"
                  + (Line.VatExemption > 0 ? $" + VAT {Numbers.Money(Line.VatExemption)}" : string.Empty)
                : string.Empty;
            var note = Line.Note is null ? string.Empty : $" · {Line.Note}";
            return price + source + amount + discount + special + note;
        }
    }

    public string NetText => Numbers.Money(Line.Net);

    public bool HasWarning => Line.StockWarning is not null;

    /// <summary>"Scan 2 serial numbers" while some are missing (docs/SPRINT-14.md §1).</summary>
    public string? MissingText => Line.SerialsMissing switch
    {
        0 => null,
        1 => "Scan 1 serial number",
        var n => $"Scan {n} serial numbers",
    };

    public bool HasMissing => Line.SerialsMissing > 0;

    /// <summary>Serials, warranty and who sold it.</summary>
    public string UnitText => string.Join(" · ", new[]
    {
        Line.Serials is { Count: > 0 } s ? "SN " + string.Join(", ", s.Select(x => SerialItem.From(x).Display)) : null,
        Line.WarrantyText, Line.SalespersonName is { } by ? $"sold by {by}" : null,
    }.Where(x => !string.IsNullOrEmpty(x)));

    public bool HasUnitText => UnitText.Length > 0;

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = isSelected;
}

public sealed record UnitChoiceRow(UnitChoice Unit, bool IsCurrent)
{
    public string Title => Unit.Code;
}

public sealed partial class PaymentMethodRow(PaymentMethodSetting method, bool isSelected) : ObservableObject
{
    public PaymentMethodSetting Method { get; } = method;

    /// <summary>Set for "Other": the ways to pay that a tap on it offers.</summary>
    public IReadOnlyList<PaymentMethodRow> Inside { get; init; } = [];

    /// <summary>The method; on "Other", the one that was picked there.</summary>
    [ObservableProperty]
    public partial string Title { get; set; } = method.Name;

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = isSelected;
}

public sealed record TenderRow(int Number, PaymentMethodSetting Method, decimal Amount, string? Reference, InstallmentInput? Installment = null)
{
    public string Title => Installment is { } i ? $"{i.Lender} · {i.Months} months · {i.ApprovalCode}" : Reference is null ? Method.Name : $"{Method.Name} · ref {Reference}";

    public string AmountText => Numbers.Money(Amount);
}

/// <summary>
/// The till: tiles, scan/search, cart with kilo and ₱-amount entry, wholesale mode, discounts, hold/resume, payment
/// with quick tender and split, and the receipt. The cart lives here until the sale is completed; every change is
/// priced again by the Application layer, which also completes the sale in one transaction.
/// </summary>
public sealed partial class TillViewModel : PageViewModel
{
    private readonly KeyboardWedgeScanner _scanner;
    private readonly INavigator _navigator;
    private readonly IUiDispatcher _dispatcher;
    private readonly IProductPhotoStore _photos;
    private readonly IPrinterSettingsStore _printerSettings;
    private readonly IReceiptPrinterService _printer;
    private readonly ILogger<TillViewModel> _logger;
    private readonly ICameraScanner _camera;
    private readonly IKitchenPrinter _kitchenPrinter;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<CartLineInput> _lines = [];
    private Guid? _categoryId;
    private Guid? _customerId;
    private bool _loaded;

    public TillViewModel(CommandRunner runner, KeyboardWedgeScanner scanner, INavigator navigator, IUiDispatcher dispatcher,
        IProductPhotoStore photos, IPrinterSettingsStore printerSettings, IReceiptPrinterService printer, ILogger<TillViewModel> logger,
        ICameraScanner camera, IKitchenPrinter kitchenPrinter, SelfOrderSignal selfOrderSignal)
        : base(runner)
    {
        _kitchenPrinter = kitchenPrinter;
        _selfOrderSignal = selfOrderSignal;
        _camera = camera;
        _scanner = scanner;
        _navigator = navigator;
        _dispatcher = dispatcher;
        _photos = photos;
        _printerSettings = printerSettings;
        _printer = printer;
        _logger = logger;
    }

    public ObservableCollection<TileRow> Tiles { get; } = [];

    public ObservableCollection<ChipRow> Categories { get; } = [];

    public ObservableCollection<CartLineRow> Lines { get; } = [];

    public ObservableCollection<UnitChoiceRow> EditUnits { get; } = [];

    public ObservableCollection<PaymentMethodRow> Methods { get; } = [];

    /// <summary>The buttons of the payment: the methods, with bank transfer and installment inside Other.</summary>
    public ObservableCollection<PaymentMethodRow> MethodButtons { get; } = [];

    public ObservableCollection<TenderRow> Tenders { get; } = [];

    public ObservableCollection<HeldCartRow> HeldCarts { get; } = [];

    public ObservableCollection<CustomerPick> CustomerResults { get; } = [];

    [ObservableProperty]
    public partial bool NoHeldCarts { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTiles), nameof(ShowPayment), nameof(ShowDone), nameof(ShowHeld), nameof(CanEditCart), nameof(ShowAddOns), nameof(ShowOrders), nameof(ShowTicket), nameof(ShowSplit), nameof(ShowChoices), nameof(CanUseBoard), nameof(CanPayFast), nameof(ShowWaiting))]
    public partial TillPanel Panel { get; set; }

    public bool ShowTiles => Panel == TillPanel.Tiles;

    public bool ShowPayment => Panel == TillPanel.Payment;

    public bool ShowDone => Panel == TillPanel.Done;

    public bool ShowHeld => Panel == TillPanel.Held;

    public bool CanEditCart => Panel is TillPanel.Tiles or TillPanel.Held or TillPanel.Orders or TillPanel.Ticket or TillPanel.Waiting;

    [ObservableProperty]
    public partial string ScanInput { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLines), nameof(CartBarText), nameof(LastItemText))]
    public partial PricedCart? Priced { get; set; }

    public bool HasLines => Lines.Count > 0;

    [ObservableProperty]
    public partial string TotalText { get; set; } = Numbers.Money(0);

    [ObservableProperty]
    public partial string SummaryText { get; set; } = string.Empty;

    /// <summary>The cart bar under the products on phones and the Z108: "3 items" (docs/SPRINT-34.md).</summary>
    public string CartBarText => Priced is { Lines.Count: > 0 } p ? $"{Numbers.Quantity(p.ItemCount)} {(p.ItemCount == 1 ? "item" : "items")}{(WholesaleAll ? " · wholesale" : string.Empty)}" : "No items yet";

    /// <summary>The item added or changed last, so the cashier sees that a tap or scan was counted.</summary>
    public string LastItemText => Selected is { } line ? $"{Numbers.Quantity(line.Line.Quantity)} {line.Line.UnitCode} · {line.Line.ScreenName}"
        : Priced is { Lines.Count: > 0 } ? "Tap to check and pay" : LastChangeText ?? "Tap an item or scan it";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CartBarText))]
    public partial bool WholesaleAll { get; set; }

    [ObservableProperty]
    public partial string CustomerName { get; set; } = string.Empty;

    /// <summary>Text typed in the customer box (search by name, code or phone).</summary>
    [ObservableProperty]
    public partial string CustomerSearch { get; set; } = string.Empty;

    /// <summary>The chosen customer's code, balance and available credit.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomer), nameof(NoCustomer))]
    public partial string? CustomerInfo { get; set; }

    public bool HasCustomer => CustomerInfo is not null;

    public bool NoCustomer => CustomerInfo is null;

    /// <summary>SC/PWD (or other special) discount entered for this sale: type, name and ID number.</summary>
    private SpecialDiscountInput? _special;

    /// <summary>Buyer details for the document (asked at or above the configured amount).</summary>
    private BuyerInput? _buyer;

    /// <summary>Who got the cashier/manager discount (optional, internal record; asked once per sale).</summary>
    private DiscountRecipientInput? _discountRecipient;

    /// <summary>What the special discount does on this cart (type, name, amounts, BNPC weekly cap left).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSpecial), nameof(NoSpecial))]
    public partial string? SpecialText { get; set; }

    public bool HasSpecial => _special is not null;

    public bool NoSpecial => _special is null;

    [ObservableProperty]
    public partial string SaleDiscountText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool SaleDiscountPercent { get; set; }

    // Line editor.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(LastItemText))]
    public partial CartLineRow? Selected { get; set; }

    public bool HasSelection => Selected is not null;

    [ObservableProperty]
    public partial string EditQuantity { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditAmount { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditDiscount { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool EditDiscountPercent { get; set; }

    [ObservableProperty]
    public partial string EditPrice { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool CanEditAmount { get; set; }

    [ObservableProperty]
    public partial bool CanEditPrice { get; set; }

    // Payment.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsReference), nameof(IsInstallment))]
    public partial PaymentMethodRow? SelectedMethod { get; set; }

    public bool NeedsReference => SelectedMethod?.Method.RequiresReference == true && !IsInstallment;

    [ObservableProperty]
    public partial string PayAmount { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PayReference { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DueText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string RemainingText { get; set; } = string.Empty;

    // Result.
    [ObservableProperty]
    public partial string ResultTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ChangeText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ReceiptText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPrintError))]
    public partial string? PrintError { get; set; }

    public bool HasPrintError => PrintError is not null;

    private ReceiptDocument? _lastReceipt;

    /// <summary>How long "Sale complete" stays on the Sell and Carinderia tills (chosen by the owner, docs/SPRINT-34.md).</summary>
    private static readonly TimeSpan SaleDoneTime = TimeSpan.FromSeconds(1.5);

    private Guid _doneSaleId;
    private int _saleDoneShown;

    /// <summary>"Sale complete" over the next sale. It closes by itself, but stays while the receipt could not be printed.</summary>
    [ObservableProperty]
    public partial bool SaleDoneOpen { get; set; }

    /// <summary>"Last change ₱19.00" beside the empty sale, because the message is gone before the money is counted out.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastItemText))]
    public partial string? LastChangeText { get; set; }

    /// <summary>The service on sale: the tiles and categories are its own. A search and a scan still find every item.</summary>
    public UniversalPOS.Domain.Catalog.BusinessArea? Area { get; set; }

    /// <summary>The food service whose prices count; null = goods, each from its own service.</summary>
    private UniversalPOS.Domain.Catalog.BusinessArea? SellingService => _fastMode ? UniversalPOS.Domain.Catalog.BusinessArea.FastFood
        : UsesOrderType && CurrentOrderType != OrderType.None ? UniversalPOS.Domain.Catalog.BusinessArea.Carinderia : null;

    /// <summary>
    /// The menu is one tap away on every screen, so leaving a sale with items asks what to do with them. False = stay here.
    /// </summary>
    private async Task<bool> MayLeaveAsync()
    {
        const string hold = "Hold it and go";
        const string clear = "Clear it and go";
        const string save = "Save the order and go";
        const string forget = "Go without saving the changes";
        if (_lines.Count == 0 || Panel == TillPanel.Done)
        {
            return true;
        }

        if (HasOrder)
        {
            // An order without changes stays under Orders as it is.
            return !_orderDirty || await _navigator.ChooseAsync("This order has changes that are not saved", [save, forget]) switch
            {
                save => await SaveOrderCoreAsync() is not null,
                forget => true,
                _ => false,
            };
        }

        if (_storeOrderId is not null)
        {
            return true; // still held under QR orders
        }

        if (_selfOrderId is not null)
        {
            return true; // still under Waiting to pay
        }

        switch (await _navigator.ChooseAsync("This sale is not paid yet", [hold, clear]))
        {
            case hold:
                await HoldAsync();
                return _lines.Count == 0;
            case clear:
                ResetCart();
                return true;
            default:
                return false;
        }
    }

    public async Task LoadAsync()
    {
        if (AppChrome.Current is { } chrome)
        {
            chrome.BeforeLeavingSale = MayLeaveAsync;
        }

        _scanner.BarcodeScanned -= OnBarcodeScanned;
        _scanner.BarcodeScanned += OnBarcodeScanned;
        await RefreshShiftAsync();
        await LoadFoodAsync();
        await LoadGadgetsAsync();
        if (_fastMode)
        {
            StartWaiting();
            await LoadBoardAsync(); // each time: the board, sold-out items and the ready list may have changed meanwhile
        }

        if (_loaded)
        {
            return;
        }

        _loaded = true;
        if (_fastMode)
        {
            return;
        }

        var (cats, error) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<TillService>().ListCategoriesAsync(TileFilter, default, Area));
        ErrorMessage = error;
        Categories.Clear();
        Categories.Add(new ChipRow(null, "All", true));
        foreach (var c in cats ?? [])
        {
            Categories.Add(new ChipRow(c.Id, c.Name, false));
        }

        await LoadTilesAsync();
    }

    /// <summary>The Carinderia till lists menu items only; the Sell till leaves them out while food service is on.</summary>
    private TillProducts TileFilter => !_food.Enabled ? TillProducts.All : _foodMode ? TillProducts.MenuOnly : TillProducts.ExceptMenu;

    public void Unload()
    {
        _scanner.BarcodeScanned -= OnBarcodeScanned;
        StopWaiting();
    }

    /// <summary>Shown above the cart when selling needs a shift and none is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShiftWarning))]
    public partial string? ShiftWarning { get; set; }

    public bool HasShiftWarning => ShiftWarning is not null;

    private async Task RefreshShiftAsync()
    {
        var (status, _) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<UniversalPOS.Application.Cash.ShiftHandler>().GetStatusAsync());
        ShiftWarning = status is { Open: null, Settings.ShiftRequired: true }
            ? "No shift open. Tap here to open one."
            : null;
    }

    [RelayCommand]
    private Task OpenDrawerScreenAsync() => _navigator.GoToAsync(Routes.CashDrawer);

    private void OnBarcodeScanned(object? sender, BarcodeScannedEventArgs e) => _dispatcher.Post(() => _ = ScanAsync(e.Code));

    /// <summary>Phones and tablets: scan with the camera (same path as a hardware scan).</summary>
    public bool CanScanWithCamera => _camera.IsSupported;

    /// <summary>The barcode button beside the scan box. A camera code goes through the same path as a hardware scan.</summary>
    [RelayCommand]
    private async Task CameraScanAsync()
    {
        var code = await ScanWithCameraAsync(_camera, "Scan an item");
        if (code is not null)
        {
            _scanner.Submit(code);
        }
    }

    /// <summary>Scanner or typed text + Enter: an exact barcode or SKU adds the item, anything else searches the tiles.</summary>
    [RelayCommand]
    private void Submit()
    {
        var text = ScanInput;
        ScanInput = string.Empty;
        if (!string.IsNullOrWhiteSpace(text))
        {
            _scanner.Submit(text);
        }
    }

    private async Task ScanAsync(string code)
    {
        if (!CanEditCart || DateCheckOpen)
        {
            return;
        }

        SaleDoneOpen &= HasPrintError; // the next customer's first item
        var (hit, error) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<TillService>().ScanAsync(code));
        if (error is not null)
        {
            ErrorMessage = error;
            return;
        }

        if (hit is { } h)
        {
            await AddAsync(h.ProductId, h.UnitId);
            return;
        }

        if (await ScanSerialAsync(code))
        {
            return;
        }

        if (_fastMode)
        {
            ErrorMessage = $"Nothing found for \"{code}\".";
            return;
        }

        // Not a code: use it as a search.
        SearchText = code;
        await LoadTilesAsync();
        if (Tiles.Count == 0)
        {
            ErrorMessage = $"Nothing found for \"{code}\".";
        }
    }

    [RelayCommand]
    private Task SearchAsync() => LoadTilesAsync();

    [RelayCommand]
    private async Task SelectCategoryAsync(ChipRow? chip)
    {
        if (chip is null)
        {
            return;
        }

        foreach (var c in Categories)
        {
            c.IsSelected = c == chip;
        }

        _categoryId = chip.Id;
        await LoadTilesAsync();
    }

    private async Task LoadTilesAsync()
    {
        if (_fastMode)
        {
            await LoadBoardAsync();
            return;
        }

        var text = SearchText;
        var category = _categoryId;
        var which = TileFilter;
        var (tiles, error) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<TillService>().ListTilesAsync(text, category,
            TillService.DefaultTileCount, default, which == TillProducts.MenuOnly, which == TillProducts.ExceptMenu,
            only: string.IsNullOrWhiteSpace(text) ? Area : null));
        if (error is not null)
        {
            ErrorMessage = error;
            return;
        }

        Tiles.Clear();
        foreach (var t in tiles ?? [])
        {
            Tiles.Add(new TileRow(t, _photos.PathFor(t.ImageFile)));
        }
    }

    [RelayCommand]
    private Task AddTileAsync(TileRow? tile)
    {
        if (tile is null)
        {
            return Task.CompletedTask;
        }

        if (tile.Tile.SoldOut)
        {
            ErrorMessage = $"{tile.Tile.Name} is sold out today. Tick it available on Today's menu to sell it.";
            return Task.CompletedTask;
        }

        if (_fastMode)
        {
            return tile.Tile.HasSizes || tile.Tile.HasMeals || tile.Tile.HasAddOns
                ? OpenPickerAsync(tile.Tile.ProductId, null)
                : AddAsync(tile.Tile.ProductId, tile.Tile.UnitId);
        }

        if (tile.Tile.HasSizes)
        {
            return AskSizeAsync(tile.Tile);
        }

        return tile.Tile.HasAddOns && FoodEnabled ? OpenAddOnsAsync(tile.Tile) : AddAsync(tile.Tile.ProductId, tile.Tile.UnitId);
    }

    /// <summary>Adds one of the unit, or one more to a plain line of the same product and unit.</summary>
    private Task AddCheckedAsync(Guid productId, Guid unitId) => ChangeAsync(lines =>
    {
        var i = lines.FindIndex(l => l.ProductId == productId && l.UnitId == unitId && l.OverridePrice is null && l.Discount == 0
                                     && l.AgreedLine is null && l.AddOnOf is null && l.Note is null && !HasAddOnsAt(lines, lines.IndexOf(l)));
        if (i >= 0)
        {
            lines[i] = lines[i] with { Quantity = lines[i].Quantity + 1, Amount = null };
            return i;
        }

        lines.Add(new CartLineInput(productId, unitId, 1));
        EnsureContainer(lines);
        return lines.Count - 1;
    });

    [RelayCommand]
    private void SelectLine(CartLineRow? row)
    {
        Selected = row == Selected ? null : row;
        foreach (var l in Lines)
        {
            l.IsSelected = l == Selected;
        }

        FillEditor();
    }

    private void FillEditor()
    {
        EditUnits.Clear();
        OnSelectionChanged();
        ShowSerials();
        if (Selected is not { } row)
        {
            return;
        }

        var input = _lines[row.Index];
        EditQuantity = Numbers.Quantity(row.Line.Quantity);
        EditAmount = input.Amount is { } a ? a.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture) : string.Empty;
        EditDiscount = input.Discount == 0 ? string.Empty : input.Discount.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
        EditDiscountPercent = input.DiscountPercent;
        EditPrice = input.OverridePrice is { } p ? p.ToString("0.00", System.Globalization.CultureInfo.CurrentCulture) : string.Empty;
        EditNote = input.Note ?? string.Empty;
        CanEditAmount = row.Line.DecimalPlaces > 0;
        CanEditPrice = row.Line.AllowPriceOverride;
        foreach (var u in row.Line.Units)
        {
            EditUnits.Add(new UnitChoiceRow(u, u.UnitId == row.Line.UnitId));
        }
    }

    /// <summary>Applies the editor: quantity (or ₱ amount for kilo items), discount and changed price.</summary>
    [RelayCommand]
    private async Task ApplyLineAsync()
    {
        if (Selected is not { } row)
        {
            return;
        }

        var index = row.Index;
        var input = _lines[index];
        decimal qty;
        decimal? amount = null;
        if (CanEditAmount && !string.IsNullOrWhiteSpace(EditAmount))
        {
            if (!Numbers.TryParse(EditAmount, out var peso) || peso <= 0)
            {
                ErrorMessage = "Enter the amount in pesos, e.g. 100.";
                return;
            }

            var (q, error) = await Runner.RunAsync((sp, _) =>
                sp.GetRequiredService<TillService>().QuantityForAmountAsync(input.ProductId, input.UnitId, peso, service: SellingService));
            if (error is not null)
            {
                ErrorMessage = error;
                return;
            }

            qty = q;
            amount = peso;
        }
        else if (!Numbers.TryParse(EditQuantity, out qty) || qty <= 0)
        {
            ErrorMessage = "Enter a quantity more than zero.";
            return;
        }

        decimal discount = 0;
        if (!string.IsNullOrWhiteSpace(EditDiscount) && !Numbers.TryParse(EditDiscount, out discount))
        {
            ErrorMessage = "Enter the discount as a number.";
            return;
        }

        decimal? price = null;
        if (CanEditPrice && !string.IsNullOrWhiteSpace(EditPrice))
        {
            if (!Numbers.TryParse(EditPrice, out var p))
            {
                ErrorMessage = "Enter the price as a number.";
                return;
            }

            price = p;
        }

        var percent = EditDiscountPercent;
        var note = string.IsNullOrWhiteSpace(EditNote) ? null : EditNote.Trim();
        if (IsSent(index) && (qty != input.Quantity || note != input.Note?.Trim()))
        {
            ErrorMessage = SentBlock(index);
            return;
        }

        await ChangeAsync(lines =>
        {
            ScaleAddOns(lines, index, qty);
            lines[index] = input with { Quantity = qty, Amount = amount, Discount = discount, DiscountPercent = percent, OverridePrice = price, Note = note, Serials = Fit(index, input.Serials, qty) };
            return index;
        });
    }

    [RelayCommand]
    private Task ChangeUnitAsync(UnitChoiceRow? choice)
    {
        if (Selected is not { } row || choice is null || choice.IsCurrent)
        {
            return Task.CompletedTask;
        }

        var index = row.Index;
        if (SentBlock(index) is { } blocked)
        {
            ErrorMessage = blocked;
            return Task.CompletedTask;
        }

        return ChangeAsync(lines =>
        {
            lines[index] = lines[index] with { UnitId = choice.Unit.UnitId, Quantity = 1, Amount = null, OverridePrice = null, Serials = null, AgreedLine = null };
            return index;
        });
    }

    [RelayCommand]
    private Task RemoveLineAsync()
    {
        if (Selected is not { } row)
        {
            return Task.CompletedTask;
        }

        var index = row.Index;
        if (SentBlock(index) is { } blocked)
        {
            ErrorMessage = blocked;
            return Task.CompletedTask;
        }

        return ChangeAsync(lines =>
        {
            RemoveLine(lines, index);
            return null;
        });
    }

    [RelayCommand]
    private Task PlusAsync(CartLineRow? row) => row is null ? Task.CompletedTask : StepAsync(row.Index, 1);

    [RelayCommand]
    private Task MinusAsync(CartLineRow? row) => row is null ? Task.CompletedTask : StepAsync(row.Index, -1);

    private Task StepAsync(int index, decimal by)
    {
        if (SentBlock(index) is { } blocked)
        {
            ErrorMessage = blocked;
            return Task.CompletedTask;
        }

        return StepCoreAsync(index, by);
    }

    private Task StepCoreAsync(int index, decimal by) => ChangeAsync(lines =>
    {
        var q = lines[index].Quantity + by;
        if (q <= 0)
        {
            RemoveLine(lines, index);
            return null;
        }

        ScaleAddOns(lines, index, q);
        lines[index] = lines[index] with { Quantity = q, Amount = null, Serials = Fit(index, lines[index].Serials, q) };
        return index;
    });

    [RelayCommand]
    private void ToggleWholesale()
    {
        if (CanEditCart)
        {
            WholesaleAll = !WholesaleAll;
        }
    }

    partial void OnWholesaleAllChanged(bool value) => _ = ChangeAsync(_ => Selected?.Index);

    [RelayCommand]
    private Task ApplySaleDiscountAsync() => ChangeAsync(_ => Selected?.Index);

    [RelayCommand]
    private async Task ClearAsync()
    {
        if (HasOrder)
        {
            if (await _navigator.ConfirmAsync("Put the order away", _orderDirty
                    ? "Clear the till without saving the changes? The order stays under Orders as it was last saved."
                    : "Clear the till? The order stays under Orders."))
            {
                ResetCart();
            }

            return;
        }

        if (_lines.Count > 0 && !await _navigator.ConfirmAsync("Clear the cart", "Remove all items from this sale?"))
        {
            return;
        }

        ResetCart();
    }

    private void ResetCart()
    {
        ResetDates();
        _lines = [];
        Lines.Clear();
        Selected = null;
        EditUnits.Clear();
        Priced = null;
        CustomerName = string.Empty;
        ClearCustomer();
        _special = null;
        _buyer = null;
        _discountRecipient = null;
        SpecialText = null;
        ResetBill();
        SaleDiscountText = string.Empty;
        SaleDiscountPercent = false;
        WholesaleAll = false;
        TotalText = Numbers.Money(0);
        SummaryText = string.Empty;
        ResetFood();
        ResetGadgets();
        ForgetStoreOrder();
        OnPropertyChanged(nameof(HasLines));
        ResetFast();
        _ = WatchLastPiecesAsync(null);
    }

    private CartInput? BuildCart(List<CartLineInput> lines)
    {
        decimal saleDiscount = 0;
        if (!string.IsNullOrWhiteSpace(SaleDiscountText) && !Numbers.TryParse(SaleDiscountText, out saleDiscount))
        {
            ErrorMessage = "Enter the sale discount as a number.";
            return null;
        }

        return new CartInput(WholesaleAll ? PriceMode.WholesaleAll : PriceMode.Auto, lines, saleDiscount, SaleDiscountPercent,
            string.IsNullOrWhiteSpace(CustomerName) ? null : CustomerName.Trim(), _customerId, _special, UsesOrderType ? CurrentOrderType : OrderType.None,
            UsesOrderType && CurrentOrderType == OrderType.Delivery ? _channelId : null,
            UsesOrderType && CurrentOrderType == OrderType.Delivery ? _channelOrderId : null, FastFood: _fastMode,
            SalespersonId: _salespersonId, QuotationId: _quotationId, ReservationId: _reservationId, JobOrderId: _jobId, SelfOrderId: _selfOrderId, StoreOrderId: lines.Count > 0 ? _storeOrderId : null);
    }

    /// <summary>Changes a copy of the lines, prices it, and keeps the change only if pricing accepts it.</summary>
    private async Task ChangeAsync(Func<List<CartLineInput>, int?> change)
    {
        await _gate.WaitAsync();
        try
        {
            ErrorMessage = null;
            var lines = _lines.ToList();
            var select = change(lines);
            var cart = BuildCart(lines);
            if (cart is null)
            {
                return;
            }

            var (priced, error) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<TillService>().PriceAsync(cart));
            if (priced is null)
            {
                ErrorMessage = error;
                return;
            }

            _lines = lines;
            if (lines.Count == 0)
            {
                ForgetStoreOrder(); // what comes next is another customer's
            }

            Show(priced, select);
            OnLinesChanged();
        }
        finally
        {
            _gate.Release();
        }
    }

    private void Show(PricedCart priced, int? select)
    {
        Priced = priced;
        Lines.Clear();
        foreach (var l in priced.Lines)
        {
            Lines.Add(new CartLineRow(l, l.Index == select, LineNote(l.Index)));
        }

        Selected = select is { } s && s < Lines.Count ? Lines[s] : null;
        FillEditor();
        TotalText = Numbers.Money(priced.Total);
        var parts = new List<string> { $"{Numbers.Quantity(priced.ItemCount)} items" };
        if (priced.LineDiscounts + priced.SaleDiscount > 0)
        {
            parts.Add($"discounts {Numbers.Money(priced.LineDiscounts + priced.SaleDiscount)}");
        }

        if (priced.SpecialDiscounts > 0)
        {
            parts.Add($"special discount {Numbers.Money(priced.SpecialDiscounts)}");
        }

        if (priced.VatExemptions > 0)
        {
            parts.Add($"VAT exempt {Numbers.Money(priced.VatExemptions)}");
        }

        if (priced.ServiceCharge > 0)
        {
            parts.Add($"{(priced.ServiceChargeLabel ?? "service charge").ToLowerInvariant()} {Numbers.Money(priced.ServiceCharge)}");
        }

        if (priced.Vat > 0)
        {
            parts.Add($"VAT {Numbers.Money(priced.Vat)}");
        }

        if (priced.MaxDiscountPercent > priced.DiscountLimitPercent)
        {
            parts.Add($"discount over {Numbers.Quantity(priced.DiscountLimitPercent)}% needs a manager");
        }

        SummaryText = string.Join(" · ", parts);
        SpecialText = _special is null ? null : SpecialSummary(priced);
        AgreedText = priced.AgreedNote;
        _ = WatchLastPiecesAsync(priced);
        OnPropertyChanged(nameof(HasLines));
        if (_fastMode)
        {
            ShowFastLines(priced);
        }
    }

    // ---- Hold / resume ----
    [RelayCommand]
    private async Task HoldAsync()
    {
        if (HasOrder)
        {
            ErrorMessage = "This is an open order: tap Save order or Put away instead.";
            return;
        }

        if (_storeOrderId is not null)
        {
            ErrorMessage = "This order is still held under QR orders. To put it away, tap Clear.";
            return;
        }

        if (_selfOrderId is not null)
        {
            ErrorMessage = "This order is still under Waiting to pay. To put it away, tap More, then Clear this order.";
            return;
        }

        var cart = BuildCart(_lines);
        if (cart is null || _lines.Count == 0)
        {
            return;
        }

        if (await RunAsync((sp, _) => sp.GetRequiredService<CheckoutHandler>().HoldAsync(new HoldCartCommand(cart))) != Guid.Empty)
        {
            ResetCart();
            Notify.Show(NoticeKind.Info, "Find it under Held carts.", "Cart held");
        }
    }

    [RelayCommand]
    private async Task ShowHeldAsync()
    {
        var rows = await RunAsync((sp, _) => sp.GetRequiredService<CheckoutHandler>().ListHeldAsync());
        if (rows is null)
        {
            return;
        }

        HeldCarts.Clear();
        foreach (var r in rows.Where(r => r.FastFood == _fastMode)) // a held order opens on the screen it was made on
        {
            HeldCarts.Add(r);
        }

        NoHeldCarts = HeldCarts.Count == 0;

        Panel = TillPanel.Held;
    }

    [RelayCommand]
    private async Task ResumeAsync(HeldCartRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (_lines.Count > 0)
        {
            ErrorMessage = "Hold or clear the current cart first.";
            return;
        }

        if (await RunAsync((sp, _) => sp.GetRequiredService<CheckoutHandler>().ResumeAsync(row.Id)) is { } cart)
        {
            await PutInCartAsync(cart);
        }
    }

    /// <summary>A held cart or a customer's own order into the empty till.</summary>
    private async Task PutInCartAsync(CartInput cart)
    {
        CustomerName = cart.CustomerName ?? string.Empty;
        if (cart.CustomerId is { } customerId)
        {
            _customerId = customerId;
            CustomerInfo = $"{CustomerName} · tap Find to see the balance";
        }

        SaleDiscountPercent = cart.SaleDiscountPercent;
        SaleDiscountText = cart.SaleDiscount == 0 ? string.Empty : cart.SaleDiscount.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
        WholesaleAll = cart.PriceMode == PriceMode.WholesaleAll;
        if (cart.OrderType != OrderType.None)
        {
            CurrentOrderType = cart.OrderType;
            SetChannel(cart.ChannelId, cart.ChannelOrderId);
        }

        RestoreGadgets(cart);
        Panel = TillPanel.Tiles;
        await ChangeAsync(lines =>
        {
            lines.AddRange(cart.Lines);
            return null;
        });
    }

    [RelayCommand]
    private void BackToTiles()
    {
        _splitLines = null;
        _splitPriced = null;
        Panel = TillPanel.Tiles;
    }

    // ---- Payment ----
    [RelayCommand]
    private async Task PayAsync()
    {
        if (HasOrder && _orderDirty && await SaveOrderCoreAsync() is null)
        {
            return;
        }

        if (Priced is not { Lines.Count: > 0 } priced)
        {
            return;
        }

        if (MissingSerials(priced) || !await SalespersonReadyAsync())
        {
            return;
        }

        _splitLines = null;
        _splitPriced = null;
        await OpenPaymentAsync(Priced ?? priced);
    }

    /// <summary>Shows the payment panel for the whole cart, or for one split bill.</summary>
    private async Task OpenPaymentAsync(PricedCart priced)
    {
        if (Methods.Count == 0)
        {
            var methods = await RunAsync((sp, _) => sp.GetRequiredService<TillService>().ListPaymentMethodsAsync());
            foreach (var m in methods ?? [])
            {
                Methods.Add(new PaymentMethodRow(m, m.IsCash));
            }
        }

        // "Charge to account" only when a customer is chosen.
        foreach (var account in Methods.Where(m => m.Method.IsAccount).ToList())
        {
            Methods.Remove(account);
        }

        if (_customerId is not null)
        {
            Methods.Add(new PaymentMethodRow(PaymentMethodSetting.Account, false));
        }

        AddInstallmentMethod();

        // A delivery channel paid by the app picks its payment method, with the app's order number as the reference.
        var channel = CurrentChannel;
        SelectedMethod = (channel?.PaymentMethodCode is { } code ? Methods.FirstOrDefault(m => m.Method.Code == code) : null)
                         ?? Methods.FirstOrDefault(m => m.Method.IsCash) ?? Methods.FirstOrDefault();
        ShowMethodButtons();
        MarkMethod();
        Tenders.Clear();
        PayAmount = PayReference = string.Empty;
        AddDepositTender(priced);
        if (channel is not null && SelectedMethod?.Method.IsCash == false && _channelOrderId is not null)
        {
            PayReference = _channelOrderId;
        }

        TipText = string.Empty;
        ShareText = null;
        DueText = Numbers.Money(priced.Total) + (_splitPriced is not null ? " (this bill)" : string.Empty);
        Selected = null;
        UpdateRemaining();
        Panel = TillPanel.Payment;
    }

    private const string OtherCode = "OTHER";

    /// <summary>Used so seldom in a store that they share the Other button (owner, docs/SPRINT-34.md).</summary>
    private static readonly string[] InsideOther = ["BANK", PaymentMethodSetting.InstallmentCode, OtherCode];

    private void ShowMethodButtons()
    {
        var inside = Methods.Where(m => InsideOther.Contains(m.Method.Code, StringComparer.OrdinalIgnoreCase))
            .OrderBy(m => string.Equals(m.Method.Code, OtherCode, StringComparison.OrdinalIgnoreCase)).ToList();
        MethodButtons.Clear();
        foreach (var m in Methods.Where(m => inside.Count < 2 || !inside.Contains(m)))
        {
            MethodButtons.Add(m);
        }

        if (inside.Count >= 2)
        {
            var other = new PaymentMethodRow(new PaymentMethodSetting(OtherCode, "Other", false, false), false) { Inside = inside };
            var account = MethodButtons.FirstOrDefault(m => m.Method.IsAccount);
            MethodButtons.Insert(account is null ? MethodButtons.Count : MethodButtons.IndexOf(account), other);
        }
    }

    private void MarkMethod()
    {
        foreach (var m in Methods)
        {
            m.IsSelected = m == SelectedMethod;
        }

        foreach (var other in MethodButtons.Where(b => b.Inside.Count > 0))
        {
            var picked = other.Inside.FirstOrDefault(m => m == SelectedMethod);
            other.IsSelected = picked is not null;
            other.Title = picked?.Title ?? other.Method.Name;
        }
    }

    /// <summary>A payment button; Other asks which way first.</summary>
    [RelayCommand]
    private async Task SelectMethodAsync(PaymentMethodRow? row)
    {
        if (row is { Inside.Count: > 0 })
        {
            var title = await _navigator.ChooseAsync("Other ways to pay", [.. row.Inside.Select(m => m.Title)]);
            row = row.Inside.FirstOrDefault(m => m.Title == title);
        }

        UseMethod(row);
    }

    private void UseMethod(PaymentMethodRow? row)
    {
        if (row is null)
        {
            return;
        }

        SelectedMethod = row;
        MarkMethod();

        PayReference = string.Empty;
        if (!row.Method.IsCash && string.IsNullOrWhiteSpace(PayAmount))
        {
            PayAmount = Remaining().ToString("0.00", System.Globalization.CultureInfo.CurrentCulture);
        }

        UpdateRemaining();
    }

    [RelayCommand]
    private void QuickTender(string? amount)
    {
        if (!decimal.TryParse(amount, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var add))
        {
            return;
        }

        if (SelectedMethod?.Method.IsCash != true)
        {
            UseMethod(Methods.FirstOrDefault(m => m.Method.IsCash));
        }

        Numbers.TryParse(PayAmount, out var current);
        PayAmount = (current + add).ToString("0.00", System.Globalization.CultureInfo.CurrentCulture);
        UpdateRemaining();
    }

    [RelayCommand]
    private void Exact()
    {
        PayAmount = Math.Max(0, Remaining(includeEntry: false)).ToString("0.00", System.Globalization.CultureInfo.CurrentCulture);
        UpdateRemaining();
    }

    partial void OnPayAmountChanged(string value) => UpdateRemaining();

    partial void OnTipTextChanged(string value) => UpdateRemaining();

    /// <summary>Adds the entered amount as one payment (for split payments) and clears the entry.</summary>
    [RelayCommand]
    private void AddTender()
    {
        var tender = EntryTender();
        if (tender is null)
        {
            return;
        }

        Tenders.Add(tender);
        PayAmount = PayReference = string.Empty;
        UpdateRemaining();
    }

    [RelayCommand]
    private void RemoveTender(TenderRow? row)
    {
        if (row?.Method.Code == PaymentMethodSetting.DepositCode)
        {
            ErrorMessage = "The deposit belongs to this pick-up. Go back and clear the cart to stop it.";
            return;
        }

        if (row is not null)
        {
            Tenders.Remove(row);
            UpdateRemaining();
        }
    }

    private TenderRow? EntryTender()
    {
        if (string.IsNullOrWhiteSpace(PayAmount))
        {
            return null;
        }

        if (!Numbers.TryParse(PayAmount, out var amount) || amount <= 0 || SelectedMethod is not { } method)
        {
            ErrorMessage = "Enter the amount received.";
            return null;
        }

        if (IsInstallment)
        {
            return InstallmentTender(method.Method, amount);
        }

        return new TenderRow(Tenders.Count + 1, method.Method, amount, string.IsNullOrWhiteSpace(PayReference) ? null : PayReference.Trim());
    }

    private decimal Remaining(bool includeEntry = true)
    {
        var due = PayTotal + Tip();
        var paid = Tenders.Sum(t => t.Amount);
        if (includeEntry && Numbers.TryParse(PayAmount, out var entry))
        {
            paid += entry;
        }

        return due - paid;
    }

    private void UpdateRemaining()
    {
        var r = Remaining();
        RemainingText = r > 0 ? $"Still due {Numbers.Money(r)}" : $"Change {Numbers.Money(-r)}";
    }

    [RelayCommand]
    private async Task CompleteAsync()
    {
        var cart = BuildCart(_splitLines ?? _lines);
        if (cart is null)
        {
            return;
        }

        var tip = Tip();
        if (tip < 0)
        {
            ErrorMessage = "Enter the tip as an amount.";
            return;
        }

        var tenders = Tenders.ToList();
        if (EntryTender() is { } entry)
        {
            tenders.Add(entry);
        }
        else if (HasError)
        {
            return;
        }

        if (tenders.Count == 0 && PayTotal > 0)
        {
            ErrorMessage = "Enter the amount received.";
            return;
        }

        if ((_splitPriced ?? Priced)?.AskBuyerDetails == true && _buyer is null)
        {
            _buyer = await AskBuyerAsync();
        }

        if ((_splitPriced ?? Priced) is { } p && p.LineDiscounts + p.SaleDiscount > 0 && _discountRecipient is null)
        {
            _discountRecipient = await AskDiscountRecipientAsync();
        }

        var buyer = _buyer is { } b && (b.Name ?? b.Address ?? b.Tin) is not null ? b : null;
        var recipient = _discountRecipient is { } r && (r.Name ?? r.IdNumber) is not null ? r : null;
        var width = _printerSettings.Get().PaperWidth;
        var orderId = _order?.Id;
        var partOfOrder = _splitLines is not null && !SplitPaysAll();
        string? lastPiece = null;
        Task<(CompleteSaleResult result, ReceiptDocument receipt)> Pay(bool sellAnyway) => RunAsync(async (sp, approvalId) =>
        {
            var checkout = sp.GetRequiredService<CheckoutHandler>();
            CompleteSaleResult result;
            try
            {
                result = await checkout.CompleteAsync(new CompleteSaleCommand(cart,
                    tenders.Select(t => new TenderInput(t.Method.Code, t.Amount, t.Reference, t.Installment)).ToList(), approvalId, buyer, recipient, orderId, tip,
                    width, sellAnyway));
            }
            catch (LastPieceException ex)
            {
                lastPiece = ex.Message;
                return default;
            }

            var receipt = await checkout.GetReceiptAsync(result.SaleId, width);
            return (result, receipt);
        });

        var outcome = await Pay(sellAnyway: false);
        if (lastPiece is not null && await _navigator.ConfirmAsync("Is it on the shelf?",
                lastPiece + "\n\nSell it only when you have the item in your hand. The stock may go below zero.", "Sell anyway", "Go back"))
        {
            outcome = await Pay(sellAnyway: true);
        }

        if (outcome.result is null)
        {
            return;
        }

        ResultTitle = $"Sale {outcome.result.SeriesNumber ?? outcome.result.Number} done · total {Numbers.Money(outcome.result.Total)}"
                      + (outcome.result.Charged > 0 ? $" · {Numbers.Money(outcome.result.Charged)} charged to account" : string.Empty)
                      + (outcome.result.CustomerBalance is { } balance
                          ? balance < 0 ? $" · advance {Numbers.Money(-balance)}" : $" · balance {Numbers.Money(balance)}"
                          : string.Empty);
        ChangeText = Numbers.Money(outcome.result.Change);
        _lastReceipt = outcome.receipt;
        ReceiptText = string.Join('\n', ReceiptBuilder.ToText(outcome.receipt));
        if (_fastMode)
        {
            Panel = TillPanel.Done; // the order number to call out stays until the next order
        }

        ResetCart();
        _resumeOrderId = partOfOrder ? orderId : null;
        NextBillText = partOfOrder ? "Next bill" : "New sale";
        ClearFastDone();
        DoneCode = outcome.result.OrderCode;
        if (!_fastMode)
        {
            await ShowSaleDoneAsync(outcome.result, outcome.receipt);
            return;
        }

        await PrintAsync(outcome.result.PaidWithCash);
        await ShowFastDoneAsync(outcome.result);
    }

    /// <summary>Prints the receipt; a failure never undoes the sale, it shows "Print again".</summary>
    /// <summary>Opens the next sale at once, with "Sale complete" over it, and prints the receipt.</summary>
    private async Task ShowSaleDoneAsync(CompleteSaleResult result, ReceiptDocument receipt)
    {
        var next = NewSaleAsync(); // clears the last receipt before its first wait, so the new one is set after it
        _lastReceipt = receipt;
        _doneSaleId = result.SaleId;
        LastChangeText = result.Change > 0 ? $"Last change {ChangeText}" : null;
        SummaryText = LastChangeText ?? string.Empty;
        SaleDoneOpen = true;
        _ = CloseSaleDoneSoonAsync();
        await PrintAsync(result.PaidWithCash);
        SaleDoneOpen |= HasPrintError; // a printer that answers late: the message comes back with the reason
        await next;
    }

    private async Task CloseSaleDoneSoonAsync()
    {
        var shown = ++_saleDoneShown;
        await Task.Delay(SaleDoneTime);
        if (shown == _saleDoneShown && !HasPrintError)
        {
            SaleDoneOpen = false;
        }
    }

    [RelayCommand]
    private void CloseSaleDone() => SaleDoneOpen = false;

    /// <summary>
    /// Print receipt on "Sale complete". The receipt prints by itself after the payment: when that failed, this prints it; otherwise it is
    /// a second copy, which is marked REPRINT, needs the right to reprint and is audited (docs/COMPLIANCE-PH.md).
    /// </summary>
    [RelayCommand]
    private async Task PrintDoneSaleAsync()
    {
        _saleDoneShown++; // no closing while it prints or a manager approves
        if (!_printerSettings.Get().CanPrint)
        {
            PrintError = "No receipt printer is set up on this device. Choose one in App settings, then print from Sales.";
            return;
        }

        if (!HasPrintError)
        {
            var width = _printerSettings.Get().PaperWidth;
            var saleId = _doneSaleId;
            var copy = await RunAsync((sp, approvalId) => sp.GetRequiredService<CheckoutHandler>().ReprintAsync(saleId, width, approvalId));
            if (copy is null)
            {
                return;
            }

            _lastReceipt = copy;
        }

        await PrintAsync(openDrawer: false);
        _ = CloseSaleDoneSoonAsync();
    }

    private async Task PrintAsync(bool openDrawer)
    {
        if (_lastReceipt is not { } receipt)
        {
            return;
        }

        PrintError = null;
        try
        {
            if (openDrawer)
            {
                await _printer.OpenCashDrawerAsync();
            }

            await _printer.PrintReceiptAsync(receipt);
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Receipt printing failed");
            PrintError = _fastMode ? "The printer did not respond. Check it and tap Print the receipt again." : "The printer did not respond. Check it and tap Print receipt.";
        }
    }

    [RelayCommand]
    private Task PrintAgainAsync() => PrintAsync(openDrawer: false);

    [RelayCommand]
    private async Task NewSaleAsync()
    {
        if (_resumeOrderId is { } resume)
        {
            _resumeOrderId = null;
            NextBillText = "New sale";
            ReceiptText = string.Empty;
            PrintError = null;
            _lastReceipt = null;
            var view = await RunAsync((sp, _) => sp.GetRequiredService<OpenOrderHandler>().GetAsync(resume));
            Panel = TillPanel.Tiles;
            if (view is not null)
            {
                await LoadOrderAsync(view);
            }

            return;
        }

        Panel = TillPanel.Tiles;
        ReceiptText = string.Empty;
        PrintError = null;
        _lastReceipt = null;
        await LoadTilesAsync();
    }

    [RelayCommand]
    private Task OpenSalesAsync() => _navigator.GoToAsync(Routes.Sales);

    /// <summary>E-wallet, load and bills are part of what this store sells (docs/SPRINT-12.md §1).</summary>
    public bool ShowServices => AppChrome.Current?.Modules.EServices != false;

    /// <summary>E-wallet cash-in/out, bank transfer, load and bills (Sprint 08d): its own quick transaction, never in the goods cart.</summary>
    [RelayCommand]
    private Task OpenServicesAsync() => _navigator.GoToAsync(Routes.Services);

    // ---- Special discount (SC/PWD) and buyer details ----
    [RelayCommand]
    private async Task SpecialDiscountAsync()
    {
        if (_lines.Count == 0)
        {
            ErrorMessage = "Add the items first, then the SC/PWD discount.";
            return;
        }

        var settings = await RunAsync((sp, _) => sp.GetRequiredService<ComplianceSettingsHandler>().GetAsync());
        if (settings is null)
        {
            return;
        }

        var rules = settings.Active(DateOnly.FromDateTime(DateTime.Now)).ToList();
        if (rules.Count == 0)
        {
            ErrorMessage = "No special discount is turned on. A manager can turn them on in BIR and discounts.";
            return;
        }

        var labels = rules.Select(r => $"{r.Code} · {r.Name}").ToList();
        var choice = await _navigator.ChooseAsync("Special discount", labels);
        var rule = choice is null ? null : rules[labels.IndexOf(choice)];
        if (rule is null)
        {
            return;
        }

        var person = await AskPersonAsync(rule);
        if (person is null)
        {
            return;
        }

        var input = new SpecialDiscountInput(rule.Code, person.Name, person.IdNumber, person.Tin);
        if (rule.AsksChild())
        {
            // For the BIR's solo parent sales book; both can be left blank.
            var child = await _navigator.PromptAsync(rule.Name, "Name of the child (optional)", "Next", 100);
            var birth = string.IsNullOrWhiteSpace(child) ? null
                : await _navigator.PromptAsync(rule.Name, "Birth date of the child, like 2020-12-31 (optional)", "OK", 10);
            DateOnly? date = null;
            if (!string.IsNullOrWhiteSpace(birth))
            {
                if (!DateOnly.TryParseExact(birth.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                {
                    ErrorMessage = "Type the child's birth date like 2020-12-31.";
                    return;
                }

                date = parsed;
            }

            input = input with { ChildName = string.IsNullOrWhiteSpace(child) ? null : child.Trim(), ChildBirthDate = date };
        }

        if (UsesOrderType && CurrentOrderType != OrderType.None)
        {
            // Food service (Sprint 08e Step 3): one person's meal, or a group sharing the bill.
            var group = await AskGroupSplitAsync();
            if (group is null)
            {
                return;
            }

            input = input with { Split = group.Value.Split, Diners = group.Value.Diners };
        }

        var previous = _special;
        _special = input;
        _specialRule = rule;
        OnSpecialChanged();
        await ChangeAsync(_ => Selected?.Index);
        if (HasError)
        {
            _special = previous;
            OnSpecialChanged();
        }
        else if (input.Split == GroupSplit.PickItems)
        {
            Notify.Show(NoticeKind.Info, _fastMode ? "Tap each item the SC/PWD ordered, then SC/PWD item." : "Select each item the SC/PWD ate and tap SC/PWD item.", "Tick their items");
        }
    }

    /// <summary>Asks for a beneficiary's name, ID number and (when the rule asks) TIN; null when cancelled.</summary>
    private async Task<BeneficiaryInput?> AskPersonAsync(SpecialDiscountRule rule)
    {
        var name = await _navigator.PromptAsync(rule.Name, "Full name as shown on the ID", "Next", 100);
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var id = await _navigator.PromptAsync(rule.Name, $"{rule.IdLabel} number", "Next", 40);
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        string? tin = null;
        if (rule.TinAsked)
        {
            tin = await _navigator.PromptAsync(rule.Name, "TIN (optional, leave blank if none)", "OK", 20);
        }

        return new BeneficiaryInput(name.Trim(), id.Trim(), string.IsNullOrWhiteSpace(tin) ? null : tin.Trim());
    }

    [RelayCommand]
    private async Task ClearSpecialAsync()
    {
        _special = null;
        SpecialText = null;
        OnSpecialChanged();
        await ChangeAsync(lines =>
        {
            for (var i = 0; i < lines.Count; i++)
            {
                lines[i] = lines[i] with { Picks = null };
            }

            return Selected?.Index;
        });
    }

    /// <summary>Asks for the buyer's name, address and TIN (all optional). Returns empty details when skipped.</summary>
    private async Task<BuyerInput> AskBuyerAsync()
    {
        var empty = new BuyerInput(null, null, null);
        if (!await _navigator.ConfirmAsync("Buyer details",
                $"This sale is {Numbers.Money(Priced?.Total ?? 0)}. Print the buyer's name, address and TIN on the receipt?", "Enter", "Skip"))
        {
            return empty;
        }

        var name = await _navigator.PromptAsync("Buyer details", "Buyer's registered name", "Next", 100);
        if (name is null)
        {
            return empty;
        }

        var address = await _navigator.PromptAsync("Buyer details", "Address (optional)", "Next", 150);
        var tin = await _navigator.PromptAsync("Buyer details", "TIN (optional)", "OK", 20);
        static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        return new BuyerInput(Clean(name), Clean(address), Clean(tin));
    }

    /// <summary>
    /// Optional record of who got a cashier or manager discount: name and ID number, kept for the store's own records and
    /// never printed. Returns an empty record when skipped, so the question is asked once per sale.
    /// </summary>
    private async Task<DiscountRecipientInput> AskDiscountRecipientAsync()
    {
        var empty = new DiscountRecipientInput(null, null);
        if (!await _navigator.ConfirmAsync("Discount record",
                $"This sale has {Numbers.Money((Priced?.LineDiscounts ?? 0) + (Priced?.SaleDiscount ?? 0))} in discounts. Record the customer's name and ID? (Optional, for the store's records only; not printed.)",
                "Record", "Skip"))
        {
            return empty;
        }

        var name = await _navigator.PromptAsync("Discount record", "Customer's name (optional)", "Next", 100);
        var id = await _navigator.PromptAsync("Discount record", "ID number (optional, e.g. company or school ID)", "OK", 30);
        static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        return new DiscountRecipientInput(Clean(name), Clean(id));
    }

    // ---- Customer (utang) ----
    [RelayCommand]
    private async Task FindCustomerAsync()
    {
        var text = string.IsNullOrWhiteSpace(CustomerSearch) && _customerId is not null ? CustomerName : CustomerSearch;
        var found = await RunAsync((sp, _) => sp.GetRequiredService<CustomerHandler>().SearchAsync(text));
        CustomerResults.Clear();
        foreach (var c in found ?? [])
        {
            CustomerResults.Add(c);
        }

        if (found is { Count: 0 })
        {
            InfoMessage = "No customer found. Tap New to add one.";
        }
    }

    [RelayCommand]
    private void PickCustomer(CustomerPick? pick)
    {
        if (pick is null)
        {
            return;
        }

        _customerId = pick.Id;
        CustomerName = pick.Name;
        CustomerSearch = string.Empty;
        CustomerResults.Clear();
        var balance = pick.Balance < 0 ? $"advance {Numbers.Money(-pick.Balance)}" : $"owes {Numbers.Money(pick.Balance)}";
        var status = pick.Status == CustomerStatus.Blocked ? " · BLOCKED" : string.Empty;
        CustomerInfo = $"{pick.Name} ({pick.Code}) · {balance} · can charge {Numbers.Money(pick.Available)}{status}";
    }

    [RelayCommand]
    private void ClearCustomer()
    {
        _customerId = null;
        CustomerInfo = null;
        CustomerSearch = string.Empty;
        CustomerResults.Clear();
        foreach (var account in Methods.Where(m => m.Method.IsAccount).ToList())
        {
            Methods.Remove(account);
        }
    }

    [RelayCommand]
    private async Task NewCustomerAsync()
    {
        var name = await _navigator.PromptAsync("New customer", "Customer name", "Next", 100);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var phone = await _navigator.PromptAsync("New customer", "Phone number (optional)", "Add", 30);
        var id = await RunAsync((sp, approvalId) => sp.GetRequiredService<CustomerHandler>().AddAsync(
            new AddCustomerCommand(null, name, phone, null, null, ApprovalId: approvalId)));
        if (id == Guid.Empty)
        {
            return;
        }

        CustomerSearch = name;
        await FindCustomerAsync();
        PickCustomer(CustomerResults.FirstOrDefault(c => c.Id == id));
        Notify.Show(NoticeKind.Success, "Customer added with no credit limit. A manager can set the limit in Customers.");
    }
}

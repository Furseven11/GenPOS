using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;
using Permissions = UniversalPOS.Domain.Identity.Permissions;

namespace UniversalPOS.App.ViewModels;

/// <summary>A line being entered on a stock document.</summary>
public sealed record StockLineRow(Guid ProductId, Guid UnitId, decimal Quantity, decimal? UnitCost, StockLineDirection Direction,
    string Title, string Detail, IReadOnlyList<string>? Serials = null, DateOnly? ExpiresOn = null);

/// <summary>
/// Opening stock, delivery or adjustment: header, lines entered by scan or search, save as draft, post, delete, reverse.
/// Posted documents are read-only; a mistake is corrected by reversing the document.
/// </summary>
public sealed partial class StockDocumentViewModel(
    CommandRunner runner,
    INavigator navigator,
    IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer,
    ILogger<StockDocumentViewModel> logger) : StockPickerViewModel(runner)
{
    private readonly List<PaymentMethodSetting> _methods = [];
    private ReceiptDocument? _slip;

    private static readonly AdjustmentReason[] ReasonValues = Enum.GetValues<AdjustmentReason>();

    private static readonly Option[] DirectionOptions =
    [
        new(new Guid("00000000-0000-0000-0000-000000000001"), "Take out of stock"),
        new(new Guid("00000000-0000-0000-0000-000000000002"), "Add to stock"),
    ];

    public StockProductPicker Picker => field ??= new(this);

    public ObservableCollection<StockLineRow> Lines { get; } = [];

    /// <summary>Serials of the item being added (docs/SPRINT-14.md §1): each scan is one unit.</summary>
    public SerialBox LineSerials { get; } = new();

    public ObservableCollection<Option> Reasons { get; } =
        new(ReasonValues.Select((r, i) => new Option(new Guid(i + 1, 0, 0, new byte[8]), InventoryText.ReasonTitle(r))));

    public ObservableCollection<Option> Directions { get; } = new(DirectionOptions);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScreenTitle), nameof(Heading), nameof(IsDelivery), nameof(IsAdjustment), nameof(HasCost), nameof(HasDates), nameof(ShowPayment), nameof(CanReverse))]
    public partial StockDocumentType Type { get; set; } = StockDocumentType.Delivery;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDraft), nameof(CanReverse), nameof(ShowPayment), nameof(CanStartAnother))]
    public partial StockDocumentStatus Status { get; set; } = StockDocumentStatus.Draft;

    [ObservableProperty]
    public partial Guid? DocumentId { get; set; }

    [ObservableProperty]
    public partial string? Number { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReverse))]
    public partial bool IsReversal { get; set; }

    [ObservableProperty]
    public partial string Supplier { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Reference { get; set; } = string.Empty;

    /// <summary>The supplier picked from the list (Sprint 08): the delivery goes on its payables ledger.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasListedSupplier), nameof(ShowPayment), nameof(SupplierHint))]
    public partial Guid? SupplierId { get; set; }

    public bool HasListedSupplier => SupplierId is not null;

    public string SupplierHint => SupplierId is null
        ? "Type a name, or tap Choose to pick a listed supplier (then the delivery is added to what we owe them)."
        : "Listed supplier: this delivery is added to what we owe them unless it is paid now.";

    [ObservableProperty]
    public partial Guid? PurchaseOrderId { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPayment))]
    public partial bool PaidNow { get; set; }

    public bool ShowPayment => IsDelivery && IsDraft && SupplierId is not null;

    public ObservableCollection<string> MethodNames { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUseDrawer))]
    public partial string? SelectedMethodName { get; set; }

    public bool CanUseDrawer => _methods.FirstOrDefault(m => m.Name == SelectedMethodName)?.IsCash == true;

    [ObservableProperty]
    public partial bool FromDrawer { get; set; } = true;

    [ObservableProperty]
    public partial string PaymentReference { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSlip))]
    public partial string? SlipText { get; set; }

    public bool HasSlip => SlipText is not null;

    [ObservableProperty]
    public partial string Notes { get; set; } = string.Empty;

    [ObservableProperty]
    public partial Option? SelectedReason { get; set; }

    [ObservableProperty]
    public partial Option? SelectedDirection { get; set; } = DirectionOptions[0];

    [ObservableProperty]
    public partial string LineQuantity { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LineCost { get; set; } = string.Empty;

    /// <summary>The expiration date on the pack; blank when there is none (docs/SPRINT-51.md).</summary>
    [ObservableProperty]
    public partial string LineExpires { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TotalLine { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool CanSeeCosts { get; set; }

    /// <summary>The words in the top bar.</summary>
    public string ScreenTitle => Type switch
    {
        StockDocumentType.Delivery => "Receive delivery",
        StockDocumentType.Adjustment => "Correct stock",
        _ => InventoryQueries.TypeTitle(Type),
    };

    public string Heading => Number is { } n
        ? $"{InventoryQueries.TypeTitle(Type)} {n}"
        : AreaQuery.Heading(Area, Type switch
        {
            StockDocumentType.Delivery => "Receive delivery",
            StockDocumentType.Adjustment => "Correct stock",
            _ => $"New {InventoryQueries.TypeTitle(Type).ToLowerInvariant()}",
        });

    public bool IsDraft => Status == StockDocumentStatus.Draft;

    public bool IsDelivery => Type == StockDocumentType.Delivery;

    public bool IsAdjustment => Type == StockDocumentType.Adjustment;

    public bool HasCost => Type is StockDocumentType.Delivery or StockDocumentType.Opening;

    /// <summary>Goods with serial numbers don't expire.</summary>
    public bool HasDates => HasCost && Area != BusinessArea.Gadgets;

    /// <summary>Goods moved between services go back with another move.</summary>
    public bool CanReverse => Status == StockDocumentStatus.Posted && !IsReversal && Type != StockDocumentType.ServiceTransfer;

    /// <summary>"From Store to Carinderia", or the service a delivery went to.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlace))]
    public partial string PlaceText { get; set; } = string.Empty;

    public bool HasPlace => PlaceText.Length > 0;

    /// <summary>Opened from the menu (the Receive module), not for one document.</summary>
    private bool _isModule;

    public bool CanStartAnother => _isModule && Status == StockDocumentStatus.Posted;

    partial void OnNumberChanged(string? value) => OnPropertyChanged(nameof(Heading));

    public async Task LoadAsync(Guid? documentId, StockDocumentType? type, Guid? productId = null)
    {
        CanSeeCosts = await RunAsync((sp, _) => sp.GetRequiredService<InventoryQueries>().CanSeeCostsAsync());
        var methods = await RunAsync((sp, _) => sp.GetRequiredService<TillService>().ListPaymentMethodsAsync());
        _methods.Clear();
        _methods.AddRange(methods ?? []);
        MethodNames.Clear();
        foreach (var m in _methods)
        {
            MethodNames.Add(m.Name);
        }

        SelectedMethodName = _methods.FirstOrDefault(m => m.IsCash)?.Name ?? _methods.FirstOrDefault()?.Name;
        OnPropertyChanged(nameof(HasDates)); // the service is known by now
        if (documentId is not { } id)
        {
            _isModule = type is null;
            Type = type ?? StockDocumentType.Delivery;
            PlaceText = IsDelivery && Area is { } to && AppChrome.Current?.Businesses.Count > 1 ? $"What you receive goes into the stock of {BusinessAreas.Title(to)}." : string.Empty;
            if (productId is { } start)
            {
                await ChooseAsync(Picker, new ListRow(start, string.Empty, string.Empty));
            }

            return;
        }

        var d = await RunAsync((sp, _) => sp.GetRequiredService<InventoryQueries>().GetDocumentAsync(id));
        if (d is null)
        {
            return;
        }

        DocumentId = d.Id;
        Type = d.Type;
        Area = d.Area ?? Area; // it stays in the service it was started in
        PlaceText = d is { Area: { } from, ToArea: { } into } ? $"From {BusinessAreas.Title(from)} to {BusinessAreas.Title(into)}"
            : d.Area is { } place && AppChrome.Current?.Businesses.Count > 1 ? $"Stock of {BusinessAreas.Title(place)}" : string.Empty;
        Status = d.Status;
        Number = d.Number;
        IsReversal = d.IsReversal;
        Supplier = d.Supplier ?? string.Empty;
        SupplierId = d.SupplierId;
        PurchaseOrderId = d.PurchaseOrderId;
        Reference = d.Reference ?? string.Empty;
        Notes = d.Notes ?? string.Empty;
        SelectedReason = d.Reason is { } r ? Reasons[Array.IndexOf(ReasonValues, r)] : null;
        Lines.Clear();
        foreach (var l in d.Lines)
        {
            Lines.Add(Row(l.ProductId, l.UnitId, l.Quantity, l.UnitCost, l.Direction, l.Name, l.UnitCode, l.Sku, l.Serials, l.ExpiresOn));
        }

        OnPropertyChanged(nameof(HasDates));
        UpdateTotal();
    }

    [RelayCommand]
    private async Task ChooseSupplierAsync()
    {
        var text = Supplier;
        var found = await RunAsync((sp, _) => sp.GetRequiredService<SupplierHandler>().SearchAsync(string.IsNullOrWhiteSpace(text) ? null : text, 30));
        if (found is null)
        {
            return;
        }

        if (found.Count == 0)
        {
            ErrorMessage = "No listed supplier matches. Add suppliers in Suppliers, or keep the typed name.";
            return;
        }

        var names = found.Select(s => $"{s.Name} ({s.Code})" + (s.Balance > 0 ? $" · we owe {Numbers.Money(s.Balance)}" : string.Empty)).ToList();
        var chosen = await navigator.ChooseAsync("Supplier", names);
        if (chosen is null)
        {
            return;
        }

        var pick = found[names.IndexOf(chosen)];
        SupplierId = pick.Id;
        Supplier = pick.Name;
        PaidNow = pick.TermsDays is null;
    }

    [RelayCommand]
    private void ClearSupplier()
    {
        SupplierId = null;
        PurchaseOrderId = null;
        PaidNow = false;
    }

    [RelayCommand]
    private async Task PrintSlipAgainAsync()
    {
        if (_slip is { } slip)
        {
            ErrorMessage = await DocumentOutput.PrintAsync(printer, logger, slip, openDrawer: false);
        }
    }

    protected override void OnChosen(StockProductPicker picker)
    {
        LineQuantity = LineExpires = string.Empty;
        _ = OpenSerialsAsync(picker.Product!);
    }

    /// <summary>The scan box opens for items with serial numbers; an adjustment also lists the units in stock to tap.</summary>
    private async Task OpenSerialsAsync(ProductDetails product)
    {
        if (AppChrome.Current?.Modules.Gadgets != true || product.SerialTracking == SerialTracking.None)
        {
            LineSerials.Close();
            return;
        }

        LineSerials.Changed -= OnSerialsChanged;
        LineSerials.Changed += OnSerialsChanged;
        LineSerials.Open(product.SerialTracking);

        // Serials are of single pieces, so the line starts with the base unit.
        Picker.SelectedUnit = Picker.Units.FirstOrDefault(u => u.Id == product.BaseUnitId) ?? Picker.SelectedUnit;
        if (IsAdjustment)
        {
            var (units, _) = await Runner.RunAsync((sp, _) => sp.GetRequiredService<SerialHandler>().InStockAsync(product.Id));
            if (Picker.Product?.Id == product.Id)
            {
                LineSerials.Offer(units ?? []);
            }
        }
    }

    /// <summary>One scan is one unit, so the quantity follows; it can still be typed higher when some are scanned later.</summary>
    private void OnSerialsChanged(object? sender, EventArgs e)
    {
        var size = Picker.Product?.Units.FirstOrDefault(u => u.UnitId == Picker.SelectedUnit?.Id)?.QuantityInBase ?? 1;
        var units = Math.Ceiling(LineSerials.Items.Count / size);
        if (!Numbers.TryParse(LineQuantity, out var now) || now < units || now == units + 1)
        {
            LineQuantity = units == 0 ? string.Empty : Numbers.Quantity(units);
        }
    }

    [RelayCommand]
    private void AddLine()
    {
        ErrorMessage = null;
        if (Picker.Product is not { } product || Picker.SelectedUnit is not { } unit)
        {
            ErrorMessage = "Scan or search for an item first.";
            return;
        }

        if (!Numbers.TryParse(LineQuantity, out var qty) || qty <= 0)
        {
            ErrorMessage = "Type a quantity more than zero.";
            return;
        }

        decimal? cost = null;
        if (HasCost)
        {
            if (!Numbers.TryParse(LineCost, out var c) || c < 0)
            {
                ErrorMessage = $"Type the cost of one {Picker.UnitCode(unit.Id)} (0 if free).";
                return;
            }

            cost = c;
        }

        var expires = HasDates ? ExpiryText.Read(LineExpires) : null;
        if (expires is { } day && day <= DateOnly.FromDateTime(DateTime.Today))
        {
            ErrorMessage = $"{ExpiryText.Date(day)} is not in the future. Look at the date on the pack again. Expired goods are not received.";
            return;
        }

        var direction = IsAdjustment && SelectedDirection == DirectionOptions[1] ? StockLineDirection.In : StockLineDirection.Out;
        if (!IsAdjustment)
        {
            direction = StockLineDirection.In;
        }

        Lines.Add(Row(product.Id, unit.Id, qty, cost, direction, product.Name, Picker.UnitCode(unit.Id), product.Sku,
            LineSerials.IsOn ? LineSerials.Texts : null, expires));
        Picker.Clear();
        LineSerials.Close();
        LineQuantity = string.Empty;
        LineCost = LineExpires = string.Empty;
        UpdateTotal();
    }

    [RelayCommand]
    private void RemoveLine(StockLineRow row)
    {
        Lines.Remove(row);
        UpdateTotal();
    }

    [RelayCommand]
    private Task SaveDraftAsync() => SaveAsync(post: false);

    [RelayCommand]
    private async Task PostAsync()
    {
        if (Lines.Count == 0)
        {
            ErrorMessage = "Add at least one line.";
            return;
        }

        if (await navigator.ConfirmAsync("Post", "Posting updates the stock and can't be edited afterwards (only reversed). Post now?",
                "Post", "Cancel"))
        {
            await SaveAsync(post: true);
        }
    }

    private async Task SaveAsync(bool post)
    {
        SupplierPaymentInput? payment = null;
        if (post && ShowPayment && PaidNow)
        {
            if (_methods.FirstOrDefault(m => m.Name == SelectedMethodName) is not { } method)
            {
                ErrorMessage = "Choose how the delivery was paid.";
                return;
            }

            payment = new SupplierPaymentInput(method.Code, method.IsCash && FromDrawer,
                string.IsNullOrWhiteSpace(PaymentReference) ? null : PaymentReference.Trim());
        }

        var command = new EditStockDocumentCommand(DocumentId, Type, Supplier, Reference,
            IsAdjustment && SelectedReason is { } r ? ReasonValues[Reasons.IndexOf(r)] : null, Notes,
            Lines.Select(l => new StockLineInput(l.ProductId, l.UnitId, l.Quantity, l.UnitCost, l.Direction, l.Serials, l.ExpiresOn)).ToList(), post,
            SupplierId: IsDelivery ? SupplierId : null, PurchaseOrderId: IsDelivery ? PurchaseOrderId : null, Payment: payment,
            Width: printerSettings.Get().PaperWidth, Area: Area);
        var result = await RunAsync((sp, approvalId) =>
            sp.GetRequiredService<InventoryHandler>().SaveAsync(command with { ApprovalId = approvalId }));
        if (result is null)
        {
            return;
        }

        DocumentId = result.DocumentId;
        if (result.Number is { } number)
        {
            Number = number;
            Status = StockDocumentStatus.Posted;
            InfoMessage = $"Posted as {number}. Stock is updated."
                          + (SupplierId is not null && payment is null ? " Added to what we owe the supplier." : string.Empty);
            OnPropertyChanged(nameof(ShowPayment));
            if (result.CashSlip is { } slip)
            {
                _slip = slip;
                SlipText = DocumentOutput.Text(slip);
                ErrorMessage = await DocumentOutput.PrintAsync(printer, logger, slip, openDrawer: true);
            }
        }
        else
        {
            Notify.Show(NoticeKind.Success, "Draft saved on this device.");
        }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (DocumentId is not { } id)
        {
            await LeaveAsync();
            return;
        }

        if (!await navigator.ConfirmAsync("Delete draft", "Delete this draft?", "Delete", "Keep"))
        {
            return;
        }

        if (await RunAsync((sp, approvalId) =>
                sp.GetRequiredService<InventoryHandler>().DeleteDraftAsync(new DeleteStockDraftCommand(id, approvalId))))
        {
            await LeaveAsync();
        }
    }

    /// <summary>The Receive module has nowhere to go back to: it starts empty again.</summary>
    private Task LeaveAsync()
    {
        if (!_isModule)
        {
            return navigator.BackAsync();
        }

        StartAnother();
        return Task.CompletedTask;
    }

    /// <summary>"Receive another delivery", after one was posted.</summary>
    [RelayCommand]
    private void StartAnother()
    {
        Lines.Clear();
        Picker.Clear();
        LineSerials.Close();
        ClearSupplier();
        _slip = null;
        SlipText = Number = null;
        DocumentId = null;
        IsReversal = false;
        Supplier = Reference = Notes = PaymentReference = LineQuantity = LineCost = LineExpires = string.Empty;
        ErrorMessage = InfoMessage = null;
        Status = StockDocumentStatus.Draft;
        UpdateTotal();
    }

    [RelayCommand]
    private async Task ReverseAsync()
    {
        if (DocumentId is not { } id
            || !await navigator.ConfirmAsync("Reverse", "This posts the opposite movements and cancels the document. Continue?",
                "Reverse", "Cancel"))
        {
            return;
        }

        var number = await RunAsync((sp, approvalId) =>
            sp.GetRequiredService<InventoryHandler>().ReverseAsync(new ReverseStockDocumentCommand(id, approvalId)));
        if (number is not null)
        {
            Status = StockDocumentStatus.Reversed;
            Notify.Show(NoticeKind.Success, $"Reversed by {number}.");
        }
    }

    private StockLineRow Row(Guid productId, Guid unitId, decimal qty, decimal? cost, StockLineDirection direction, string name,
        string unitCode, string sku, IReadOnlyList<string>? serials = null, DateOnly? expires = null)
    {
        var sign = IsAdjustment ? (direction == StockLineDirection.In ? "+" : "−") : string.Empty;
        var costText = cost is { } c && CanSeeCosts ? $" × {Numbers.Money(c)} = {Numbers.Money(c * qty)}" : string.Empty;
        return new StockLineRow(productId, unitId, qty, cost, direction, name, $"{sku} · {sign}{Numbers.Quantity(qty)} {unitCode}{costText}"
            + (expires is { } day ? $" · expires {ExpiryText.Date(day)}" : string.Empty)
            + (serials is { Count: > 0 } ? "\nSN " + string.Join(", ", serials.Select(s => SerialItem.From(s).Display)) : string.Empty), serials, expires);
    }

    private void UpdateTotal()
    {
        TotalLine = HasCost && CanSeeCosts
            ? $"{Lines.Count} line(s) · total cost {Numbers.Money(Lines.Sum(l => (l.UnitCost ?? 0m) * l.Quantity))}"
            : $"{Lines.Count} line(s)";
    }
}

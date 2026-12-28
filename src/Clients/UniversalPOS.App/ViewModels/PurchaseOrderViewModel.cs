using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Domain.Purchasing;

namespace UniversalPOS.App.ViewModels;

public sealed record PurchaseOrderLineRow(Guid ProductId, Guid UnitId, decimal Quantity, decimal UnitCost, string Title, string Detail);

/// <summary>
/// A purchase order: lines entered like a delivery, save as draft, mark ordered, share the text with the supplier,
/// receive (opens a delivery with the open quantities), cancel.
/// </summary>
public sealed partial class PurchaseOrderViewModel : StockPickerViewModel
{
    /// <summary>Pause after the last key before suggestions load (short enough to feel instant, long enough not to search every key).</summary>
    private static readonly TimeSpan SuggestDelay = TimeSpan.FromMilliseconds(250);

    private readonly INavigator _navigator;
    private readonly IFileExchange _files;
    private readonly UniversalPOS.App.Services.ICameraScanner _camera;
    private CancellationTokenSource? _suggest;
    private Guid? _orderId;
    private Guid _supplierId;
    private string _text = string.Empty;

    public PurchaseOrderViewModel(CommandRunner runner, INavigator navigator, IFileExchange files, UniversalPOS.App.Services.ICameraScanner camera)
        : base(runner)
    {
        _navigator = navigator;
        _files = files;
        _camera = camera;
        Picker = new StockProductPicker(this);
        Picker.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StockProductPicker.SearchText))
            {
                _ = SuggestSoonAsync(Picker.SearchText);
            }
        };
    }

    public StockProductPicker Picker { get; }

    public ObservableCollection<PurchaseOrderLineRow> Lines { get; } = [];

    [ObservableProperty]
    public partial string Heading { get; set; } = "New purchase order";

    [ObservableProperty]
    public partial string SupplierName { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDraft), nameof(IsOpen), nameof(CanCancel), nameof(StatusText))]
    public partial PurchaseOrderStatus Status { get; set; } = PurchaseOrderStatus.Draft;

    public bool IsDraft => Status == PurchaseOrderStatus.Draft;

    public bool IsOpen => Status is PurchaseOrderStatus.Ordered or PurchaseOrderStatus.PartlyReceived;

    public bool CanCancel => _orderId is not null && (IsDraft || Status == PurchaseOrderStatus.Ordered);

    public string StatusText => PurchaseOrderText.Status(Status);

    [ObservableProperty]
    public partial string ExpectedOn { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Notes { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LineQuantity { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LineCost { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TotalLine { get; set; } = string.Empty;

    public async Task LoadAsync(Guid? orderId, Guid? supplierId)
    {
        _orderId = orderId;
        await LoadCategoriesAsync(Picker);
        if (orderId is not { } id)
        {
            _supplierId = supplierId ?? Guid.Empty;
            var supplier = await RunAsync((sp, _) => sp.GetRequiredService<SupplierHandler>().GetAsync(_supplierId));
            SupplierName = supplier?.Name ?? string.Empty;
            return;
        }

        var d = await RunAsync((sp, _) => sp.GetRequiredService<PurchaseOrderHandler>().GetAsync(id));
        if (d is null)
        {
            return;
        }

        _supplierId = d.SupplierId;
        _text = d.Text;
        Heading = $"Purchase order {d.Number}";
        SupplierName = d.SupplierName;
        Status = d.Status;
        OnPropertyChanged(nameof(CanCancel));
        ExpectedOn = d.ExpectedOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty;
        Notes = d.Notes ?? string.Empty;
        Lines.Clear();
        foreach (var l in d.Lines)
        {
            var progress = d.Status == PurchaseOrderStatus.Draft ? string.Empty : $" · received {Numbers.Quantity(l.Received)} · open {Numbers.Quantity(l.Open)}";
            Lines.Add(new PurchaseOrderLineRow(l.ProductId, l.UnitId, l.Ordered, l.ExpectedUnitCost, l.Name,
                $"{l.Sku} · {Numbers.Quantity(l.Ordered)} {l.UnitCode} × {Numbers.Money(l.ExpectedUnitCost)}{progress}"));
        }

        UpdateTotal();
    }

    /// <summary>Suggestions as the user types a name, SKU or barcode; each key restarts the short wait.</summary>
    private async Task SuggestSoonAsync(string text)
    {
        _suggest?.Cancel();
        var pending = _suggest = new CancellationTokenSource();
        try
        {
            await Task.Delay(SuggestDelay, pending.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await SuggestAsync(Picker, text, pending.Token);
    }

    [RelayCommand]
    private Task FindProductAsync()
    {
        _suggest?.Cancel();
        return FindAsync(Picker);
    }

    /// <summary>The barcode button in the add-item box: camera on phones and tablets; a scanner types into the box.</summary>
    [RelayCommand]
    private async Task ScanItemAsync()
    {
        var code = await ScanWithCameraAsync(_camera, "Scan the item to order");
        if (code is null)
        {
            return;
        }

        _suggest?.Cancel();
        Picker.SearchText = code;
        _suggest?.Cancel();
        await FindAsync(Picker);
    }

    [RelayCommand]
    private Task ChooseResultAsync(ListRow row) => ChooseAsync(Picker, row);

    protected override void OnChosen(StockProductPicker picker) => LineQuantity = string.Empty;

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

        if (!Numbers.TryParse(string.IsNullOrWhiteSpace(LineCost) ? "0" : LineCost, out var cost) || cost < 0)
        {
            ErrorMessage = "Type the expected cost of one unit (0 if not known yet).";
            return;
        }

        var code = Picker.UnitCode(unit.Id);
        Lines.Add(new PurchaseOrderLineRow(product.Id, unit.Id, qty, cost, product.Name,
            $"{product.Sku} · {Numbers.Quantity(qty)} {code} × {Numbers.Money(cost)}"));
        Picker.Clear();
        LineQuantity = LineCost = string.Empty;
        UpdateTotal();
    }

    [RelayCommand]
    private void RemoveLine(PurchaseOrderLineRow row)
    {
        Lines.Remove(row);
        UpdateTotal();
    }

    [RelayCommand]
    private Task SaveDraftAsync() => SaveAsync(markOrdered: false);

    [RelayCommand]
    private Task OrderAsync() => SaveAsync(markOrdered: true);

    private async Task SaveAsync(bool markOrdered)
    {
        DateOnly? expected = null;
        if (!string.IsNullOrWhiteSpace(ExpectedOn))
        {
            if (!DateOnly.TryParseExact(ExpectedOn.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var e))
            {
                ErrorMessage = "Pick the expected date from the calendar, or clear it.";
                return;
            }

            expected = e;
        }

        var command = new SavePurchaseOrderCommand(_orderId, _supplierId, expected, string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim(),
            Lines.Select(l => new PurchaseOrderLineInput(l.ProductId, l.UnitId, l.Quantity, l.UnitCost)).ToList(), markOrdered);
        var id = await RunAsync((sp, approvalId) => sp.GetRequiredService<PurchaseOrderHandler>().SaveAsync(command with { ApprovalId = approvalId }));
        if (id == Guid.Empty)
        {
            return;
        }

        // Shown only after the order is saved in the database.
        await LoadAsync(id, null);
        Notify.Show(NoticeKind.Success,
            markOrdered ? "Share it with the supplier, then tap Receive delivery when it arrives." : "You can finish it later from Purchase orders.",
            markOrdered ? "Purchase order saved and ordered" : "Draft saved");
    }

    [RelayCommand]
    private async Task ReceiveAsync()
    {
        if (_orderId is not { } id)
        {
            return;
        }

        var draft = await RunAsync((sp, approvalId) => sp.GetRequiredService<PurchaseOrderHandler>().StartDeliveryAsync(id, approvalId));
        if (draft != Guid.Empty)
        {
            await _navigator.GoToAsync(Routes.StockDocument, new Dictionary<string, object> { [Routes.IdParameter] = draft });
        }
    }

    [RelayCommand]
    private async Task CancelOrderAsync()
    {
        if (_orderId is not { } id || !await Notify.ConfirmAsync("Cancel this purchase order?", "The supplier order is closed. Items already received stay in stock.", "Cancel order", "Keep order"))
        {
            return;
        }

        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<PurchaseOrderHandler>().CancelAsync(id, approvalId)))
        {
            await LoadAsync(id, null);
            Notify.Show(NoticeKind.Info, "The order was cancelled. Nothing was received.", "Order cancelled");
        }
    }

    [RelayCommand]
    private async Task ShareAsync()
    {
        if (string.IsNullOrEmpty(_text))
        {
            return;
        }

        var saved = await RunAsync((_, _) => _files.SaveTextFileAsync($"{Heading.Replace(' ', '-')}.txt", _text));
        if (saved is not null)
        {
            InfoMessage = $"Saved to {saved}. Send it to the supplier by message or email.";
        }
    }

    private void UpdateTotal() =>
        TotalLine = $"{Lines.Count} line(s) · expected total {Numbers.Money(Lines.Sum(l => decimal.Round(l.Quantity * l.UnitCost, 2)))}";
}

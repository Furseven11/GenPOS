using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.App.ViewModels;

public sealed record SupplierLineRow(SupplierLedgerRow Line)
{
    public string Title => $"{Line.Description} · {(Line.Amount > 0 ? "+" : "−")}{Numbers.Money(Math.Abs(Line.Amount))}";

    public string Detail => $"{Line.LocalTime:MMM d, yyyy h:mm tt}" + (Line.Reference is null ? string.Empty : $" · {Line.Reference}")
                            + (Line.DueDate is { } due ? $" · due {due:MMM d}" : string.Empty)
                            + $" · balance {Numbers.Money(Line.BalanceAfter)}";

    public bool CanVoid => Line.CanVoid;
}

/// <summary>One supplier: what we owe, the ledger, pay (from the drawer or outside), adjust, void a payment, new purchase order.</summary>
public sealed partial class SupplierViewModel(
    CommandRunner runner,
    INavigator navigator,
    IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer,
    ILogger<SupplierViewModel> logger) : PageViewModel(runner)
{
    private Guid _id;
    private ReceiptDocument? _slip;
    private readonly List<PaymentMethodSetting> _methods = [];

    public ObservableCollection<SupplierLineRow> Lines { get; } = [];

    public ObservableCollection<string> MethodNames { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUseDrawer))]
    public partial string? SelectedMethodName { get; set; }

    public bool CanUseDrawer => _methods.FirstOrDefault(m => m.Name == SelectedMethodName)?.IsCash == true;

    [ObservableProperty]
    public partial string Heading { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Detail { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BalanceText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Amount { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool FromDrawer { get; set; } = true;

    [ObservableProperty]
    public partial string Reference { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Note { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSlip))]
    public partial string? SlipText { get; set; }

    public bool HasSlip => SlipText is not null;

    public async Task LoadAsync(Guid id)
    {
        _id = id;
        var result = await RunAsync(async (sp, _) =>
            (await sp.GetRequiredService<SupplierHandler>().GetAsync(id), await sp.GetRequiredService<TillService>().ListPaymentMethodsAsync()));
        if (result.Item1 is not { } d)
        {
            return;
        }

        Heading = $"{d.Name} ({d.Code})";
        Detail = string.Join(" · ", new[]
        {
            d.TermsDays is { } t ? $"{t} days terms" : "pay on delivery", d.ContactPerson, d.Phone, d.Address,
            d.Tin is null ? null : $"TIN {d.Tin}",
        }.Where(x => !string.IsNullOrWhiteSpace(x)));
        BalanceText = $"We owe {Numbers.Money(d.Balance)}"
                      + (d.Overdue > 0 ? $" · OVERDUE {Numbers.Money(d.Overdue)}" : string.Empty)
                      + (d.DueSoon > 0 ? $" · due in 7 days {Numbers.Money(d.DueSoon)}" : string.Empty);
        Lines.Clear();
        foreach (var l in d.Recent)
        {
            Lines.Add(new SupplierLineRow(l));
        }

        _methods.Clear();
        _methods.AddRange(result.Item2 ?? []);
        MethodNames.Clear();
        foreach (var m in _methods)
        {
            MethodNames.Add(m.Name);
        }

        SelectedMethodName ??= _methods.FirstOrDefault(m => m.IsCash)?.Name ?? _methods.FirstOrDefault()?.Name;
        OnPropertyChanged(nameof(CanUseDrawer));
    }

    [RelayCommand]
    private async Task PayAsync()
    {
        SlipText = null;
        if (!Numbers.TryParse(Amount, out var amount) || amount <= 0)
        {
            ErrorMessage = "Type the amount paid.";
            return;
        }

        if (_methods.FirstOrDefault(m => m.Name == SelectedMethodName) is not { } method)
        {
            ErrorMessage = "Choose how it was paid.";
            return;
        }

        var drawer = method.IsCash && FromDrawer;
        if (!await navigator.ConfirmAsync("Pay supplier",
                $"Record {Numbers.Money(amount)} paid by {method.Name}{(drawer ? " from the cash drawer" : string.Empty)}?", "Record", "Cancel"))
        {
            return;
        }

        var (id, reference, note, width) = (_id, string.IsNullOrWhiteSpace(Reference) ? null : Reference.Trim(),
            string.IsNullOrWhiteSpace(Note) ? null : Note.Trim(), printerSettings.Get().PaperWidth);
        var result = await RunAsync((sp, approvalId) => sp.GetRequiredService<SupplierHandler>().PayAsync(
            new PaySupplierCommand(id, amount, new SupplierPaymentInput(method.Code, drawer, reference), note, approvalId), width));
        if (result.Result is null)
        {
            return;
        }

        Amount = Reference = Note = string.Empty;
        Notify.Show(NoticeKind.Success, $"Recorded {result.Result.Number}. We now owe {Numbers.Money(result.Result.Balance)}.");
        if (result.Slip is { } slip)
        {
            _slip = slip;
            SlipText = DocumentOutput.Text(slip);
            ErrorMessage = await DocumentOutput.PrintAsync(printer, logger, slip, openDrawer: true);
        }

        await LoadAsync(_id);
    }

    [RelayCommand]
    private async Task PrintAgainAsync()
    {
        if (_slip is { } slip)
        {
            ErrorMessage = await DocumentOutput.PrintAsync(printer, logger, slip, openDrawer: false);
        }
    }

    [RelayCommand]
    private async Task AdjustAsync()
    {
        var text = await navigator.PromptAsync("Adjust balance", "Amount to add (e.g. 150) or take off (e.g. -150):", "Next", 20);
        if (text is null)
        {
            return;
        }

        if (!Numbers.TryParse(text, out var amount) || amount == 0)
        {
            ErrorMessage = "Type an amount other than zero.";
            return;
        }

        var reason = await navigator.PromptAsync("Adjust balance", "Reason (shown in the ledger):", "Save");
        if (string.IsNullOrWhiteSpace(reason))
        {
            return;
        }

        var id = _id;
        if (await RunAsync((sp, approvalId) => sp.GetRequiredService<SupplierHandler>().AdjustAsync(new AdjustSupplierCommand(id, amount, reason, approvalId))))
        {
            Notify.Show(NoticeKind.Success, "Balance adjusted.");
            await LoadAsync(_id);
        }
    }

    [RelayCommand]
    private async Task VoidAsync(SupplierLineRow? row)
    {
        if (row is null || !row.CanVoid)
        {
            return;
        }

        var reason = await navigator.PromptAsync("Void payment", "Why is this payment voided?", "Void");
        if (string.IsNullOrWhiteSpace(reason))
        {
            return;
        }

        var tx = row.Line.Id;
        if (await RunAsync((sp, approvalId) =>
                sp.GetRequiredService<SupplierHandler>().VoidPaymentAsync(new VoidSupplierPaymentCommand(tx, reason, approvalId))))
        {
            Notify.Show(NoticeKind.Success, "Payment voided.");
            await LoadAsync(_id);
        }
    }

    [RelayCommand]
    private Task EditAsync() => navigator.GoToAsync(Routes.SupplierEdit, new Dictionary<string, object> { [Routes.IdParameter] = _id });

    [RelayCommand]
    private Task NewOrderAsync() => navigator.GoToAsync(Routes.PurchaseOrder, new Dictionary<string, object> { [Routes.SupplierParameter] = _id });
}

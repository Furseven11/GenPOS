using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.App.ViewModels;

/// <summary>One sale: lines, payments, reprint (marked REPRINT, approval) and same-day void (reason, approval).</summary>
public sealed partial class SaleDetailsViewModel(
    CommandRunner runner,
    INavigator navigator,
    IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer,
    ILogger<SaleDetailsViewModel> logger) : PageViewModel(runner)
{
    private Guid _id;

    public ObservableCollection<ListRow> LineRows { get; } = [];

    public ObservableCollection<string> PaymentRows { get; } = [];

    [ObservableProperty]
    public partial string Heading { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Detail { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Totals { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? VoidText { get; set; }

    [ObservableProperty]
    public partial bool CanVoid { get; set; }

    [ObservableProperty]
    public partial string ReceiptText { get; set; } = string.Empty;

    public async Task LoadAsync(Guid id)
    {
        _id = id;
        var d = await RunAsync((sp, _) => sp.GetRequiredService<SalesQueries>().GetAsync(id));
        if (d is null)
        {
            return;
        }

        Heading = $"Sale {d.Number}";
        Detail = $"{d.OccurredAt:MMM d, yyyy h:mm tt} · {d.CashierName}"
                 + (d.CustomerName is null ? string.Empty : $" · {d.CustomerName}")
                 + (d.PriceMode == PriceMode.WholesaleAll ? " · wholesale prices" : string.Empty);
        LineRows.Clear();
        foreach (var l in d.Lines)
        {
            var source = l.PriceSource switch
            {
                LinePriceSource.Break or LinePriceSource.WholesaleAll => " · wholesale",
                LinePriceSource.Override => $" · price changed from {Numbers.Money(l.ListPrice)}",
                _ => string.Empty,
            };
            var discount = l.Discount > 0 ? $" · less {Numbers.Money(l.Discount)}" : string.Empty;
            LineRows.Add(new ListRow(Guid.Empty, $"{l.Name} — {Numbers.Money(l.Net)}",
                $"{Numbers.Quantity(l.Quantity)} {l.UnitCode} × {Numbers.Money(l.UnitPrice)}{source}{discount}"));
        }

        PaymentRows.Clear();
        foreach (var p in d.Payments)
        {
            PaymentRows.Add($"{p.MethodName}: {Numbers.Money(p.Tendered)}" + (p.Reference is null ? string.Empty : $" (ref {p.Reference})"));
        }

        Totals = $"Total {Numbers.Money(d.Total)} · VAT {Numbers.Money(d.Vat)} · change {Numbers.Money(d.Change)}"
                 + (d.Discounts > 0 ? $" · discounts {Numbers.Money(d.Discounts)}" : string.Empty);
        VoidText = d.IsVoided ? $"VOIDED by {d.VoidNumber}: {d.VoidReason}" : null;
        CanVoid = d.CanVoidToday;
    }

    [RelayCommand]
    private async Task ReprintAsync()
    {
        var width = printerSettings.Get().PaperWidth;
        var id = _id;
        var receipt = await RunAsync((sp, approvalId) => sp.GetRequiredService<CheckoutHandler>().ReprintAsync(id, width, approvalId));
        if (receipt is null)
        {
            return;
        }

        ReceiptText = string.Join('\n', ReceiptBuilder.ToText(receipt));
        try
        {
            await printer.PrintReceiptAsync(receipt);
            InfoMessage = "Reprinted.";
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Reprint failed");
            ErrorMessage = "The printer did not respond. The receipt is shown below.";
        }
    }

    [RelayCommand]
    private async Task VoidAsync()
    {
        var reason = await navigator.PromptAsync("Void sale", "Why is this sale voided? The stock goes back. A manager must approve.", "Void");
        if (string.IsNullOrWhiteSpace(reason))
        {
            return;
        }

        var id = _id;
        var number = await RunAsync((sp, approvalId) => sp.GetRequiredService<CheckoutHandler>().VoidAsync(new VoidSaleCommand(id, reason, approvalId)));
        if (number is not null)
        {
            await LoadAsync(id);
            InfoMessage = $"Voided ({number}). The stock was put back.";
        }
    }
}

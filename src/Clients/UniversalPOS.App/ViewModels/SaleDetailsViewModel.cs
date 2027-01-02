using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.App.ViewModels;

public sealed record SaleLineRow(SaleLineView Line, string Title, string Detail, bool CanClaim);

/// <summary>One sale: lines, payments, reprint (marked REPRINT, approval) and same-day void (reason, approval).</summary>
public sealed partial class SaleDetailsViewModel(
    CommandRunner runner,
    INavigator navigator,
    IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer,
    ILogger<SaleDetailsViewModel> logger) : PageViewModel(runner)
{
    private Guid _id;
    private string? _saleNumber;
    private DateOnly _soldOn;
    private string? _customer;

    /// <summary>The fast order this sale made that the kitchen may still be working on ("A27").</summary>
    private string? _kitchenOrder;

    public ObservableCollection<SaleLineRow> LineRows { get; } = [];

    public ObservableCollection<string> PaymentRows { get; } = [];

    public ObservableCollection<ReturnRow> ReturnRows { get; } = [];

    [ObservableProperty]
    public partial bool HasReturns { get; set; }

    [ObservableProperty]
    public partial string? SpecialText { get; set; }

    [ObservableProperty]
    public partial bool CanReturn { get; set; }

    [ObservableProperty]
    public partial bool IsVoided { get; set; }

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

    /// <summary>The buyer can still swap the printed receipt for a handwritten one.</summary>
    [ObservableProperty]
    public partial bool CanReplace { get; set; }

    [ObservableProperty]
    public partial string? ReplacedText { get; set; }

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

        _saleNumber = d.SeriesNumber ?? d.Number;
        _soldOn = DateOnly.FromDateTime(d.OccurredAt.LocalDateTime);
        _customer = d.CustomerName;
        Heading = d.SeriesNumber is null ? $"Sale {d.Number}" : $"Sale {d.SeriesNumber} ({d.Number})";
        Detail = $"{d.OccurredAt:MMM d, yyyy h:mm tt} · {d.CashierName}"
                 + (d.OrderCode is null ? string.Empty : $" · order {d.OrderCode}")
                 + (d.CustomerName is null ? string.Empty : $" · {d.CustomerName}")
                 + (d.PriceMode == PriceMode.WholesaleAll ? " · wholesale prices" : string.Empty)
                 + (d.BuyerName is null ? string.Empty : $" · buyer {d.BuyerName}")
                 + (d.DiscountRecipient is null ? string.Empty : $" · discount for {d.DiscountRecipient}");
        _kitchenOrder = d.OrderInKitchen ? d.OrderCode : null;
        SpecialText = d.SpecialType is null
            ? null
            : $"{d.SpecialType} discount {Numbers.Money(d.SpecialDiscounts)}"
              + (d.VatExemptions > 0 ? $" · VAT exemption {Numbers.Money(d.VatExemptions)}" : string.Empty);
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
            var extra = string.Concat(
                l.Serials is { Count: > 0 } serials ? "\nSN " + string.Join(", ", serials.Select(s => SerialItem.From(s).Display)) : string.Empty,
                l.WarrantyText is null ? string.Empty : $"\nWarranty: {l.WarrantyText}",
                l.SalespersonName is null ? string.Empty : $"\nSold by {l.SalespersonName}");
            LineRows.Add(new SaleLineRow(l, $"{(l.ParentLineNumber is null ? string.Empty : "+ ")}{l.Name}{(l.MealName is null ? string.Empty : $" · {l.MealName}")} — {Numbers.Money(l.Net)}",
                $"{l.BundleText ?? $"{Numbers.Quantity(l.Quantity)} {l.UnitCode} × {Numbers.Money(l.UnitPrice)}"}{source}{discount}{extra}",
                !d.IsVoided && AppChrome.Current?.Modules.Gadgets == true && (l.Serials is { Count: > 0 } || l.WarrantyText is not null)));
        }

        PaymentRows.Clear();
        foreach (var p in d.Payments)
        {
            PaymentRows.Add($"{p.MethodName}: {Numbers.Money(p.Tendered)}" + (p.Reference is null ? string.Empty : $" (ref {p.Reference})"));
        }

        Totals = $"Total {Numbers.Money(d.Total)} · VAT {Numbers.Money(d.Vat)} · change {Numbers.Money(d.Change)}"
                 + (d.Discounts > 0 ? $" · discounts {Numbers.Money(d.Discounts)}" : string.Empty)
                 + (d.Returned > 0 ? $" · returned {Numbers.Money(d.Returned)}" : string.Empty);
        VoidText = d.IsVoided ? $"VOIDED by {d.VoidNumber}: {d.VoidReason}" : null;
        IsVoided = d.IsVoided;
        CanVoid = d.CanVoidToday;
        CanReturn = !d.IsVoided;
        ReturnRows.Clear();
        if (d.HasReturns)
        {
            var returns = await RunAsync((sp, _) => sp.GetRequiredService<ReturnHandler>().PreviewAsync(id));
            foreach (var r in returns?.Returns ?? [])
            {
                ReturnRows.Add(r);
            }
        }

        HasReturns = ReturnRows.Count > 0;
        var replaced = await RunAsync((sp, _) => Maybe(sp.GetRequiredService<HandwrittenDocumentHandler>().GetAsync(id)));
        ReplacedText = replaced?.Value is { } r1
            ? $"Replaced by handwritten document {r1.ManualNumber} of {r1.ManualDate:MMM d, yyyy}: {r1.Reason}"
            : null;
        CanReplace = !d.IsVoided && !HasReturns && replaced is { Value: null };
        CanVoid = CanVoid && ReplacedText is null;
    }

    private sealed record Found(HandwrittenView? Value);

    private static async Task<Found> Maybe(Task<HandwrittenView?> find) => new(await find);

    /// <summary>
    /// The buyer gave the printed receipt back and got a handwritten one: note its number, so the BIR summary deducts this sale.
    /// </summary>
    [RelayCommand]
    private async Task ReplaceAsync()
    {
        const string title = "Handwritten document";
        var number = await navigator.PromptAsync(title,
            "For a buyer who needs a handwritten document: take the printed receipt back and attach it to the booklet's copy. Enter the number on the booklet.",
            "Next", 40);
        if (string.IsNullOrWhiteSpace(number))
        {
            return;
        }

        var dateText = await navigator.PromptAsync(title, "Date on the handwritten document, like 2027-01-31. Leave blank for today.", "Next", 10);
        if (dateText is null)
        {
            return;
        }

        var date = DateOnly.FromDateTime(DateTime.Today);
        if (!string.IsNullOrWhiteSpace(dateText)
            && !DateOnly.TryParseExact(dateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
        {
            ErrorMessage = "Type the date like 2027-01-31.";
            return;
        }

        var reason = await navigator.PromptAsync(title, "Why does the buyer need it? A manager must approve.", "Save");
        if (string.IsNullOrWhiteSpace(reason))
        {
            return;
        }

        var id = _id;
        var saved = await RunAsync((sp, approvalId) => sp.GetRequiredService<HandwrittenDocumentHandler>().RecordAsync(
            new RecordHandwrittenCommand(id, number, date, reason, approvalId)));
        if (saved is not null)
        {
            await LoadAsync(id);
            Notify.Show(NoticeKind.Success, $"Handwritten document {saved.ManualNumber} recorded.");
        }
    }

    /// <summary>A claim for one unit of a line, with the sale already filled in (docs/SPRINT-14.md §2).</summary>
    [RelayCommand]
    private async Task ClaimAsync(SaleLineRow? row)
    {
        if (row is null)
        {
            return;
        }

        var serial = row.Line.Serials switch
        {
            null or { Count: 0 } => null,
            { Count: 1 } one => one[0],
            { } many => await navigator.ChooseAsync("Which unit is the claim for?", many),
        };
        if (serial is null && row.Line.Serials is { Count: > 1 })
        {
            return;
        }

        await navigator.GoToAsync(Routes.Job, new Dictionary<string, object>
        {
            [Routes.JobParameter] = new JobStart(JobKind.Claim, serial, row.Line.Name, null, _saleNumber, _soldOn, _customer),
        });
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
            Notify.Show(NoticeKind.Success, "Reprinted.");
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
        var order = _kitchenOrder;
        var number = await RunAsync((sp, approvalId) => sp.GetRequiredService<CheckoutHandler>().VoidAsync(new VoidSaleCommand(id, reason, approvalId)));
        if (number is not null)
        {
            await LoadAsync(id);
            if (order is not null)
            {
                await navigator.ConfirmAsync($"Stop order {order}", $"Tell the kitchen to stop order {order}. It is off the ready list.", "OK", "Close");
            }

            await PrintVoidAsync();
            InfoMessage ??= $"Voided ({number}). The stock was put back.";
        }
    }

    [RelayCommand]
    private async Task PrintVoidAsync()
    {
        var width = printerSettings.Get().PaperWidth;
        var id = _id;
        var document = await RunAsync((sp, _) => sp.GetRequiredService<CheckoutHandler>().GetVoidDocumentAsync(id, width));
        if (document is not null)
        {
            await PrintDocumentAsync(document, "Void slip printed.");
        }
    }

    [RelayCommand]
    private Task ReturnItemsAsync() =>
        navigator.GoToAsync(Routes.SaleReturn, new Dictionary<string, object> { [Routes.IdParameter] = _id });

    [RelayCommand]
    private async Task PrintReturnAsync(ReturnRow? row)
    {
        if (row is null)
        {
            return;
        }

        var width = printerSettings.Get().PaperWidth;
        var document = await RunAsync((sp, _) => sp.GetRequiredService<ReturnHandler>().GetDocumentAsync(row.Id, width, reprint: true));
        if (document is not null)
        {
            await PrintDocumentAsync(document, $"Return {row.Number} reprinted.");
        }
    }

    private async Task PrintDocumentAsync(ReceiptDocument document, string done)
    {
        ReceiptText = string.Join('\n', ReceiptBuilder.ToText(document));
        try
        {
            await printer.PrintReceiptAsync(document);
            InfoMessage = done;
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Printing failed");
            ErrorMessage = "The printer did not respond. The slip is shown below.";
        }
    }
}

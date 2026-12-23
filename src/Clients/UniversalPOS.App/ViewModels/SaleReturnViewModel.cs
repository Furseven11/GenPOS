using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.App.ViewModels;

/// <summary>One line of the sale that can be returned: how many come back and whether they go back on the shelf.</summary>
public sealed partial class ReturnLineRow(ReturnableLine line) : ObservableObject
{
    public ReturnableLine Line { get; } = line;

    public string Title => Line.Name;

    public string Detail =>
        !Line.Returnable
            ? "Not returnable"
            : $"Sold {Numbers.Quantity(Line.Sold)} {Line.UnitCode}"
              + (Line.Returned > 0 ? $" · returned {Numbers.Quantity(Line.Returned)}" : string.Empty)
              + $" · {Numbers.Money(Line.NetPerUnit)} each";

    /// <summary>The units still with the customer: scan or tap the ones that come back.</summary>
    public SerialBox Serials { get; } = new();

    /// <summary>Opens the scan box and lets the quantity follow it.</summary>
    public void OpenSerials()
    {
        if (!CanReturn || Line.Serials is not { Count: > 0 } units)
        {
            return;
        }

        Serials.Open(SerialTracking.Serial, null, units, onlyChoices: true);
        Serials.Changed += (_, _) => QuantityText = Serials.Items.Count == 0 ? string.Empty : Numbers.Quantity(Serials.Items.Count);
    }

    public void All()
    {
        foreach (var unit in Line.Serials ?? [])
        {
            if (Serials.IsOn && Serials.Items.All(i => i.Text != unit))
            {
                Serials.Add(unit);
            }
        }

        QuantityText = Numbers.Quantity(Line.Left);
    }

    public bool CanReturn => Line.Returnable && Line.Left > 0;

    public bool ShowsRestock => CanReturn && Line.TracksStock;

    /// <summary>Quantity to return (blank = none).</summary>
    [ObservableProperty]
    public partial string QuantityText { get; set; } = string.Empty;

    /// <summary>Goes back on the shelf (off = damaged, no stock comes back).</summary>
    [ObservableProperty]
    public partial bool Restock { get; set; } = true;
}

/// <summary>Return items of a sale: quantities, restock, refund method and reason; manager approval; prints the return slip.</summary>
public sealed partial class SaleReturnViewModel(
    CommandRunner runner,
    INavigator navigator,
    IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer,
    ILogger<SaleReturnViewModel> logger) : PageViewModel(runner)
{
    private Guid _saleId;

    public ObservableCollection<ReturnLineRow> LineRows { get; } = [];

    public ObservableCollection<RefundMethodChoice> Methods { get; } = [];

    [ObservableProperty]
    public partial string Heading { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Detail { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanTake))]
    public partial string? Blocked { get; set; }

    public bool CanTake => Blocked is null && !IsDone;

    [ObservableProperty]
    public partial RefundMethodChoice? SelectedMethod { get; set; }

    [ObservableProperty]
    public partial string Reason { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanTake))]
    public partial bool IsDone { get; set; }

    [ObservableProperty]
    public partial string ResultText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ReceiptText { get; set; } = string.Empty;

    public async Task LoadAsync(Guid saleId)
    {
        _saleId = saleId;
        var p = await RunAsync((sp, _) => sp.GetRequiredService<ReturnHandler>().PreviewAsync(saleId));
        if (p is null)
        {
            return;
        }

        Heading = $"Return items · sale {p.SeriesNumber ?? p.SaleNumber}";
        Detail = $"{p.OccurredAt:MMM d, yyyy h:mm tt} · total {Numbers.Money(p.Total)} · returns within {p.WindowDays} days";
        Blocked = p.Blocked;
        LineRows.Clear();
        foreach (var l in p.Lines)
        {
            var row = new ReturnLineRow(l);
            row.OpenSerials();
            LineRows.Add(row);
        }

        Methods.Clear();
        foreach (var m in p.Methods)
        {
            Methods.Add(m);
        }

        SelectedMethod = Methods.FirstOrDefault();
    }

    [RelayCommand]
    private void ReturnAll()
    {
        foreach (var row in LineRows.Where(r => r.CanReturn))
        {
            row.All();
        }
    }

    [RelayCommand]
    private async Task TakeReturnAsync()
    {
        var lines = new List<ReturnLineInput>();
        foreach (var row in LineRows.Where(r => r.CanReturn && !string.IsNullOrWhiteSpace(r.QuantityText)))
        {
            if (!Numbers.TryParse(row.QuantityText, out var quantity) || quantity < 0)
            {
                ErrorMessage = $"{row.Title}: enter the quantity as a number.";
                return;
            }

            if (quantity > row.Line.Left)
            {
                ErrorMessage = $"{row.Title}: only {Numbers.Quantity(row.Line.Left)} can still be returned.";
                return;
            }

            if (quantity > 0)
            {
                lines.Add(new ReturnLineInput(row.Line.LineNumber, quantity, row.Restock || !row.Line.TracksStock,
                    row.Serials.Items.Count == 0 ? null : row.Serials.Texts));
            }
        }

        if (lines.Count == 0)
        {
            ErrorMessage = "Enter how many of each item come back.";
            return;
        }

        if (SelectedMethod is not { } method)
        {
            ErrorMessage = "Choose how the money goes back.";
            return;
        }

        if (string.IsNullOrWhiteSpace(Reason))
        {
            ErrorMessage = "Enter the reason for the return.";
            return;
        }

        if (!await navigator.ConfirmAsync("Return items", $"Return {lines.Count} item(s) and refund by {method.Name}? A manager must approve.",
                "Return", "Cancel"))
        {
            return;
        }

        var command = new ReturnSaleCommand(_saleId, lines, method.Code, Reason.Trim());
        var width = printerSettings.Get().PaperWidth;
        var outcome = await RunAsync(async (sp, approvalId) =>
        {
            var handler = sp.GetRequiredService<ReturnHandler>();
            var result = await handler.ReturnAsync(command with { ApprovalId = approvalId });
            var document = await handler.GetDocumentAsync(result.ReturnId, width);
            return (result, document);
        });
        if (outcome.result is null)
        {
            return;
        }

        IsDone = true;
        ResultText = $"Return {outcome.result.Number} done · refund {Numbers.Money(outcome.result.Refund)} by {outcome.result.RefundMethod}"
                     + (outcome.result.CustomerBalance is { } balance ? $" · customer balance {Numbers.Money(balance)}" : string.Empty);
        ReceiptText = string.Join('\n', ReceiptBuilder.ToText(outcome.document));
        try
        {
            if (outcome.result.CashOut)
            {
                await printer.OpenCashDrawerAsync();
            }

            await printer.PrintReceiptAsync(outcome.document);
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Return slip printing failed");
            ErrorMessage = "The printer did not respond. The slip is shown below; reprint it from the sale.";
        }
    }

    [RelayCommand]
    private Task DoneAsync() => navigator.BackAsync();
}

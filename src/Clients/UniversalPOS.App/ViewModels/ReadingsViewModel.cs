using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UniversalPOS.App.Hardware;
using UniversalPOS.App.Services.Ui;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Cash;

namespace UniversalPOS.App.ViewModels;

public sealed record ReadingListRow(ReadingRow Row)
{
    public string Title => $"{(Row.Type == ReadingType.Z ? "Z-reading" : "X-reading")} {Row.Number} · net {Numbers.Money(Row.NetSales)}";

    public string Detail => $"{Row.CreatedAtLocal:MMM d, yyyy h:mm tt} · business day {Row.BusinessDate:MMM d} · {Row.Detail}";
}

/// <summary>
/// X-readings (one per closed shift) and Z-readings (end of day, Z-counter, grand totals) of this terminal:
/// take today's Z, view and reprint past readings.
/// </summary>
public sealed partial class ReadingsViewModel(CommandRunner runner, INavigator navigator, IPrinterSettingsStore printerSettings,
    IReceiptPrinterService printer, ILogger<ReadingsViewModel> logger, UniversalPOS.App.Services.Sync.SyncCenter sync)
    : PageViewModel(runner)
{
    private ReceiptDocument? _lastDocument;

    public ObservableCollection<ReadingListRow> Rows { get; } = [];

    [ObservableProperty]
    public partial DateTime? From { get; set; } = DateTime.Today.AddDays(-7);

    [ObservableProperty]
    public partial DateTime? To { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string ZStatus { get; set; } = string.Empty;

    private ZCheck? _check;

    [ObservableProperty]
    public partial bool CanTakeZ { get; set; }

    [ObservableProperty]
    public partial string DocumentText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial ReadingListRow? Selected { get; set; }

    public bool HasSelection => Selected is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPrintError))]
    public partial string? PrintError { get; set; }

    public bool HasPrintError => PrintError is not null;

    public async Task LoadAsync()
    {
        var check = await RunAsync((sp, _) => sp.GetRequiredService<ReadingHandler>().CheckZAsync());
        if (check is not null)
        {
            _check = check;
            CanTakeZ = check.CanTake;
            ZStatus = check.CanTake
                ? $"Ready: Z-reading number {check.NextZCounter} covers {check.Day:MMM d, yyyy} ({check.Documents} document(s))."
                : check.Blocked ?? string.Empty;
        }

        await ListAsync();
    }

    [RelayCommand]
    private async Task ListAsync()
    {
        var from = DateOnly.FromDateTime(From ?? DateTime.Today);
        var to = DateOnly.FromDateTime(To ?? DateTime.Today);
        if (to < from)
        {
            ErrorMessage = "The end date is before the start date.";
            return;
        }

        var rows = await RunAsync((sp, _) => sp.GetRequiredService<ReadingHandler>().ListAsync(from, to));
        if (rows is null)
        {
            return;
        }

        Rows.Clear();
        foreach (var r in rows.OrderByDescending(r => r.CreatedAtLocal))
        {
            Rows.Add(new ReadingListRow(r));
        }

        if (rows.Count == 0)
        {
            InfoMessage = "No readings in this period.";
        }
    }

    [RelayCommand]
    private async Task TakeZAsync()
    {
        var day = _check?.Day is { } d ? $"{d:MMM d, yyyy}" : "the day";
        var message = _check is { ClosesToday: false }
            ? $"Take the Z-reading of {day} now? It closes that day and cannot be undone. Today stays open for selling."
            : $"Take the Z-reading of {day} now? After it, this counter can't sell, void or take payments again until tomorrow. It cannot be undone.";
        if (!await navigator.ConfirmAsync("Z-reading", message,
                "Take Z-reading", "Cancel"))
        {
            return;
        }

        var width = printerSettings.Get().PaperWidth;
        var z = await RunAsync((sp, approvalId) => sp.GetRequiredService<ReadingHandler>().TakeZAsync(width, approvalId));
        if (z is null)
        {
            return;
        }

        sync.Kick(); // end of day: upload the day's records while the Z prints (Sprint 10)
        await PrintAsync(z.Document);
        await LoadAsync();
        InfoMessage = $"Z-reading {z.Number} done · net sales {Numbers.Money(z.NetSales)} · grand total {Numbers.Money(z.PresentGrandTotal)}.";
    }

    [RelayCommand]
    private async Task OpenAsync(ReadingListRow? row)
    {
        Selected = row;
        if (row is null)
        {
            return;
        }

        var width = printerSettings.Get().PaperWidth;
        var doc = await RunAsync((sp, _) => sp.GetRequiredService<ReadingHandler>().GetDocumentAsync(row.Row.Id, width));
        if (doc is not null)
        {
            _lastDocument = doc;
            DocumentText = string.Join('\n', ReceiptBuilder.ToText(doc));
        }
    }

    [RelayCommand]
    private async Task ReprintAsync()
    {
        if (Selected is not { } row)
        {
            return;
        }

        var width = printerSettings.Get().PaperWidth;
        var doc = await RunAsync((sp, approvalId) => sp.GetRequiredService<ReadingHandler>().GetDocumentAsync(row.Row.Id, width, reprint: true,
            approvalId: approvalId));
        if (doc is not null)
        {
            await PrintAsync(doc);
        }
    }

    [RelayCommand]
    private Task PrintAgainAsync() => _lastDocument is null ? Task.CompletedTask : PrintAsync(_lastDocument);

    private async Task PrintAsync(ReceiptDocument document)
    {
        _lastDocument = document;
        DocumentText = string.Join('\n', ReceiptBuilder.ToText(document));
        PrintError = null;
        try
        {
            await printer.PrintReceiptAsync(document);
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Reading printing failed");
            PrintError = "The printer did not respond. Check it and tap Print again.";
        }
    }
}

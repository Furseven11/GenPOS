using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Abstractions.Hardware;

namespace UniversalPOS.App.Hardware;

/// <summary>
/// The receipt printer chosen in Printer settings. "Preview only" prints nothing (the till shows the receipt on screen);
/// "Network" sends ESC/POS over TCP. The ZCS built-in printer joins here when its SDK arrives.
/// </summary>
public sealed partial class ConfigurablePrinter(IPrinterSettingsStore settings, ILogger<ConfigurablePrinter> logger) : IReceiptPrinterService
{
    public Task<PrinterStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var s = settings.Get();
        return Task.FromResult(s.Kind == PrinterKind.Network && !string.IsNullOrWhiteSpace(s.Host)
            ? new PrinterStatus(PrinterState.Ready)
            : new PrinterStatus(PrinterState.NotConfigured, "Receipts show on screen only."));
    }

    public async Task PrintReceiptAsync(ReceiptDocument receipt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var s = settings.Get();
        if (!IsNetwork(s))
        {
            return;
        }

        await EscPos.SendAsync(s.Host!, s.Port, EscPos.Receipt(receipt), cancellationToken);
        LogPrinted(logger, receipt.Lines.Count);
    }

    public Task PrintTestPageAsync(CancellationToken cancellationToken = default)
    {
        var s = settings.Get();
        var lines = new List<ReceiptLine>
        {
            new ReceiptTextLine("UniversalPOS", ReceiptAlignment.Center, Bold: true, DoubleSize: true),
            new ReceiptTextLine("Printer test", ReceiptAlignment.Center),
            new ReceiptSeparatorLine(),
            new ReceiptColumnsLine("Paper", $"{(int)s.PaperWidth} mm"),
            new ReceiptColumnsLine("Columns", UniversalPOS.Application.Sales.ReceiptBuilder.Columns(s.PaperWidth).ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new ReceiptTextLine("0123456789012345678901234567890123456789012345678"),
            new ReceiptFeedLine(3),
        };
        return PrintReceiptAsync(new ReceiptDocument(s.PaperWidth, lines), cancellationToken);
    }

    public async Task OpenCashDrawerAsync(CancellationToken cancellationToken = default)
    {
        var s = settings.Get();
        if (IsNetwork(s) && s.OpenDrawerOnCash)
        {
            await EscPos.SendAsync(s.Host!, s.Port, EscPos.OpenDrawer(), cancellationToken);
        }
    }

    private static bool IsNetwork(PrinterSettings s) => s.Kind == PrinterKind.Network && !string.IsNullOrWhiteSpace(s.Host);

    [LoggerMessage(Level = LogLevel.Information, Message = "Receipt sent to the network printer ({LineCount} lines)")]
    private static partial void LogPrinted(ILogger logger, int lineCount);
}

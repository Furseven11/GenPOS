using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Abstractions.Hardware;

namespace UniversalPOS.App.Hardware;

/// <summary>
/// The receipt printer chosen in Printer settings. "Preview only" prints nothing (the till shows the receipt on screen);
/// "Network" sends ESC/POS over TCP (LAN or Wi-Fi printers); "Bluetooth" sends it to a paired Bluetooth printer;
/// "PcPrinter" sends it to a printer installed in Windows, such as a USB one. The ZCS built-in printer joins here when its
/// SDK arrives.
/// </summary>
public sealed partial class ConfigurablePrinter(IPrinterSettingsStore settings, IBluetoothPrinterLink bluetooth, IPcPrinterLink pcPrinters,
    ILogger<ConfigurablePrinter> logger)
    : IReceiptPrinterService
{
    public Task<PrinterStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var s = settings.Get();
        return Task.FromResult(s.CanPrint
            ? new PrinterStatus(PrinterState.Ready)
            : new PrinterStatus(PrinterState.NotConfigured, "Receipts show on screen only."));
    }

    public async Task PrintReceiptAsync(ReceiptDocument receipt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var s = settings.Get();
        if (!s.CanPrint)
        {
            return;
        }

        await SendAsync(s, EscPos.Receipt(receipt), cancellationToken);
        LogPrinted(logger, s.Kind, receipt.Lines.Count);
    }

    private Task SendAsync(PrinterSettings s, byte[] data, CancellationToken cancellationToken) => s.Kind switch
    {
        PrinterKind.Bluetooth => bluetooth.SendAsync(s.BluetoothAddress!, data, cancellationToken),
        PrinterKind.PcPrinter => pcPrinters.SendAsync(s.PcPrinterName!, data, cancellationToken),
        _ => EscPos.SendAsync(s.Host!, s.Port, data, cancellationToken),
    };

    public Task PrintTestPageAsync(CancellationToken cancellationToken = default)
    {
        var s = settings.Get();
        var lines = new List<ReceiptLine>
        {
            new ReceiptTextLine("TindahanMate POS", ReceiptAlignment.Center, Bold: true, DoubleSize: true),
            new ReceiptTextLine("Printer test", ReceiptAlignment.Center),
            new ReceiptSeparatorLine(),
            new ReceiptColumnsLine("Paper", $"{(int)s.PaperWidth} mm"),
            new ReceiptColumnsLine("Columns", UniversalPOS.Application.Sales.ReceiptBuilder.Columns(s.PaperWidth).ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new ReceiptTextLine("0123456789012345678901234567890123456789012345678"),
            new ReceiptBarcodeLine("4800000000019", "EAN13"),
            new ReceiptQrLine("TindahanMate POS"),
            new ReceiptFeedLine(3),
        };
        return PrintReceiptAsync(new ReceiptDocument(s.PaperWidth, lines), cancellationToken);
    }

    public async Task OpenCashDrawerAsync(CancellationToken cancellationToken = default)
    {
        var s = settings.Get();
        if (s.CanPrint && s.OpenDrawerOnCash)
        {
            await SendAsync(s, EscPos.OpenDrawer(), cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Receipt sent to the {Kind} printer ({LineCount} lines)")]
    private static partial void LogPrinted(ILogger logger, PrinterKind kind, int lineCount);
}

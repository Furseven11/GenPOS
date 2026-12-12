using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Abstractions.Hardware;

namespace UniversalPOS.App.Hardware;

/// <summary>Placeholder printer until the ZCS SDK arrives. Prints nothing; logs line counts only (no content).</summary>
public sealed partial class LoggingNoOpPrinter(ILogger<LoggingNoOpPrinter> logger) : IReceiptPrinterService
{
    public Task<PrinterStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new PrinterStatus(PrinterState.NotConfigured, "No printer driver installed yet."));

    public Task PrintReceiptAsync(ReceiptDocument receipt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        LogPrint(logger, receipt.Lines.Count, (int)receipt.PaperWidth);
        return Task.CompletedTask;
    }

    public Task PrintTestPageAsync(CancellationToken cancellationToken = default)
    {
        LogPrint(logger, 0, 0);
        return Task.CompletedTask;
    }

    public Task OpenCashDrawerAsync(CancellationToken cancellationToken = default)
    {
        LogDrawer(logger);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "No-op printer: receipt with {LineCount} lines ({PaperWidth} mm) not printed")]
    private static partial void LogPrint(ILogger logger, int lineCount, int paperWidth);

    [LoggerMessage(Level = LogLevel.Information, Message = "No-op printer: cash drawer open requested")]
    private static partial void LogDrawer(ILogger logger);
}

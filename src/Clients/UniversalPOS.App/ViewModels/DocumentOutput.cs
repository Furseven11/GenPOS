using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Sales;

namespace UniversalPOS.App.ViewModels;

/// <summary>Shows a printed document as text and prints it; a printer failure never undoes what was recorded.</summary>
internal static class DocumentOutput
{
    public const string PrinterFailed = "The printer did not respond. Check it and tap Print again.";

    public static string Text(ReceiptDocument document) => string.Join('\n', ReceiptBuilder.ToText(document));

    /// <returns>Null when printed, otherwise the message to show.</returns>
    public static async Task<string?> PrintAsync(IReceiptPrinterService printer, ILogger logger, ReceiptDocument document, bool openDrawer)
    {
        try
        {
            if (openDrawer)
            {
                await printer.OpenCashDrawerAsync();
            }

            await printer.PrintReceiptAsync(document);
            return null;
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Printing failed");
            return PrinterFailed;
        }
    }
}

using System.Globalization;
using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Food;

namespace UniversalPOS.App.Hardware;

/// <summary>
/// Which printer each kitchen station uses on this device (Sprint 08e Step 2): empty = the receipt printer, or the
/// address of a LAN/Wi-Fi printer ("192.168.1.60" or "192.168.1.60:9100"). Device setting in Preferences, not synced.
/// </summary>
public interface IKitchenPrinterStore
{
    string? Get(Guid? stationId);

    void Set(Guid? stationId, string? address);
}

public sealed class PreferencesKitchenPrinterStore : IKitchenPrinterStore
{
    private static string Key(Guid? stationId) => "kitchen.printer." + (stationId?.ToString("N") ?? "default");

    public string? Get(Guid? stationId) => Preferences.Default.Get<string?>(Key(stationId), null);

    public void Set(Guid? stationId, string? address) =>
        Preferences.Default.Set(Key(stationId), string.IsNullOrWhiteSpace(address) ? null : address.Trim());

    /// <summary>Splits "host" or "host:port"; false when the text is not a usable address.</summary>
    public static bool TryParse(string? text, out string host, out int port)
    {
        host = string.Empty;
        port = PrinterSettings.DefaultPort;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Trim().Split(':');
        if (parts.Length > 2 || parts[0].Length == 0 || parts[0].Contains(' ', StringComparison.Ordinal))
        {
            return false;
        }

        if (parts.Length == 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535))
        {
            return false;
        }

        host = parts[0];
        return true;
    }
}

/// <summary>Sends a kitchen ticket to its station's printer, or to the receipt printer when the station has none.</summary>
public interface IKitchenPrinter
{
    /// <summary>True when the ticket went to a printer; false when this device only shows it on screen.</summary>
    Task<bool> PrintAsync(KitchenTicketPrint ticket, CancellationToken cancellationToken = default);
}

public sealed partial class KitchenPrinter(IKitchenPrinterStore stations, IPrinterSettingsStore receiptSettings, IReceiptPrinterService receipt,
    ILogger<KitchenPrinter> logger) : IKitchenPrinter
{
    public async Task<bool> PrintAsync(KitchenTicketPrint ticket, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        var address = stations.Get(ticket.StationId) ?? (ticket.StationId is null ? null : stations.Get(null));
        if (PreferencesKitchenPrinterStore.TryParse(address, out var host, out var port))
        {
            await EscPos.SendAsync(host, port, EscPos.Receipt(ticket.Document), cancellationToken);
            LogSent(logger, ticket.StationName, "LAN");
            return true;
        }

        if (!receiptSettings.Get().CanPrint)
        {
            return false;
        }

        await receipt.PrintReceiptAsync(ticket.Document, cancellationToken);
        LogSent(logger, ticket.StationName, "receipt");
        return true;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Kitchen ticket for {Station} sent to the {Printer} printer")]
    private static partial void LogSent(ILogger logger, string station, string printer);
}

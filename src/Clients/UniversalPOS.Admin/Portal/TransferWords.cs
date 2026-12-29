using System.Globalization;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Portal;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Admin.Portal;

/// <summary>Stock transfers in the owner's words, the same on the report, the list and the transfer itself.</summary>
internal static class TransferWords
{
    public static string Status(PortalTransferRow t) => Status(t.Status, t.Problem, t.Late);

    public static string Status(StockTransferStatus status, StockTransferProblem problem, bool late) => problem switch
    {
        StockTransferProblem.ReceivedTwice => "Received twice",
        StockTransferProblem.ReceivedAfterCancel => "Received after cancel",
        _ => late ? "Late" : StockTransferQueries.StatusText(status),
    };

    public static string Kind(PortalTransferRow t) => Kind(t.Status, t.Problem, t.Late);

    public static string Kind(StockTransferStatus status, StockTransferProblem problem, bool late) =>
        problem != StockTransferProblem.None ? "error"
        : late || status == StockTransferStatus.Difference ? "warning"
        : status == StockTransferStatus.Completed ? "success"
        : "neutral";

    public static string Step(StockTransferEntry e, bool reversed) => e.Type switch
    {
        StockTransferEntryType.Receipt => reversed ? "Received (taken back)" : e.MoreComing ? "Received, the rest is coming" : "Received",
        StockTransferEntryType.ReceiptReversal => "Receipt taken back",
        StockTransferEntryType.PutBack => "Put back into stock",
        StockTransferEntryType.Loss => "Recorded as a loss",
        _ => "Cancelled",
    };

    /// <summary>"2 SACK (50 KG)".</summary>
    public static string Quantity(StockTransferLine line, decimal quantityInBase) =>
        StockTransferQueries.QuantityText(quantityInBase, line.UnitSize.Value, line.UnitCode, line.BaseUnitCode, CultureInfo.InvariantCulture);

    /// <summary>A unit as people read it: two IMEIs with a slash between them.</summary>
    public static string Unit(string serial) => serial.Replace(UnitSerial.Pair.ToString(), " / ", StringComparison.Ordinal);

    public static string Items(StockTransfer t, StockTransferEntry e) => e.Lines.Count == 0
        ? e.Type == StockTransferEntryType.Receipt ? "Nothing arrived" : string.Empty
        : string.Join(", ", e.Lines.Select(l => t.Lines.First(x => x.LineNumber == l.LineNumber) is var line ? $"{Quantity(line, l.QuantityInBase.Value)} {line.ProductName}" : string.Empty));
}

using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Admin.Portal;

/// <summary>Stock changes in the owner's words.</summary>
internal static class StockWords
{
    public static string Movement(string type) => type switch
    {
        nameof(StockMovementType.Opening) => "Opening stock",
        nameof(StockMovementType.Receipt) => "Delivery",
        nameof(StockMovementType.AdjustmentIn) => "Added",
        nameof(StockMovementType.AdjustmentOut) => "Taken out",
        nameof(StockMovementType.ConversionOut) or nameof(StockMovementType.ConversionIn) => "Repacked",
        nameof(StockMovementType.CountVariance) => "Count",
        nameof(StockMovementType.Sale) => "Sale",
        nameof(StockMovementType.Return) => "Customer return",
        nameof(StockMovementType.Ingredient) => "Used in a dish",
        nameof(StockMovementType.TransferOut) => "Sent to another branch",
        nameof(StockMovementType.TransferIn) => "From another branch",
        nameof(StockMovementType.TransferBack) => "Transfer returned",
        nameof(StockMovementType.WarrantyOut) => "Given under warranty",
        _ => type,
    };

    /// <summary>A transfer without a transfer record stayed in the branch: it went to another service.</summary>
    public static string Movement(PortalStockEntry h) => h is { TransferId: null, Type: nameof(StockMovementType.TransferOut) } ? "Sent to another service"
        : h is { TransferId: null, Type: nameof(StockMovementType.TransferIn) } ? "From another service" : Movement(h.Type);

    public static string Document(string type) => type switch
    {
        nameof(StockDocumentType.Delivery) => "Delivery",
        nameof(StockDocumentType.Adjustment) => "Correction",
        nameof(StockDocumentType.Count) => "Count",
        nameof(StockDocumentType.Opening) => "Opening stock",
        nameof(StockDocumentType.ServiceTransfer) => "Transfer to another service",
        _ => type,
    };

    /// <summary>"Transfer, Store to Carinderia": a transfer names both services.</summary>
    public static string Document(PortalStockDocument d) => d is { Service: { } from, ToService: { } to }
        ? $"Transfer, {BusinessAreas.Title(from)} to {BusinessAreas.Title(to)}" : Document(d.Type);

    public static string Reason(string? reason) => reason switch
    {
        nameof(AdjustmentReason.TheftOrLoss) => "Theft or loss",
        nameof(AdjustmentReason.OwnUse) => "Own use",
        _ => reason ?? string.Empty,
    };

    public static string Change(decimal delta) => (delta > 0 ? "+" : string.Empty) + FormNumbers.Text(delta);
}

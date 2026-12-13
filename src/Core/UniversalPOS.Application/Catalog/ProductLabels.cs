using System.Globalization;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Catalog;

/// <summary>
/// What a product's shelf/barcode label shows (Sprint 08b). <see cref="Code"/> is what the bars and the QR code hold, so
/// scanning either adds the item at the till.
/// </summary>
/// <param name="Symbology">"EAN13" for a 13-digit code with a valid check digit, otherwise "CODE128".</param>
public sealed record ProductLabel(Guid ProductId, string Name, string Sku, string? Code, string Symbology, decimal? Price, string UnitCode)
{
    public bool HasCode => Code is not null;

    public string PriceText => Price is { } p ? "P" + p.ToString("#,##0.00", CultureInfo.InvariantCulture) + " / " + UnitCode : "No price";
}

public static class ProductLabels
{
    /// <summary>Label from the product's details: the first barcode of the base unit (else any barcode) and the base price.</summary>
    public static ProductLabel From(ProductDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        var baseUnit = details.Units.FirstOrDefault(u => u.IsBase);
        var code = details.Barcodes.FirstOrDefault(b => b.UnitId == details.BaseUnitId)?.Code ?? details.Barcodes.FirstOrDefault()?.Code;
        return new ProductLabel(details.Id, details.Name, details.Sku, code, SymbologyOf(code), baseUnit?.Price, baseUnit?.UnitCode ?? "?");
    }

    public static string SymbologyOf(string? code) =>
        code is { Length: 13 } && code.All(char.IsAsciiDigit) && BarcodeRules.HasValidCheckDigit(code) ? "EAN13" : "CODE128";

    /// <summary>
    /// The label as a printer document: name, price, the barcode (printer's own command), the QR code and the SKU. Sized
    /// by the printer's paper width; several labels go one after another with a cut after each.
    /// </summary>
    public static ReceiptDocument ToReceipt(IReadOnlyList<ProductLabel> labels, PaperWidth width)
    {
        ArgumentNullException.ThrowIfNull(labels);
        var lines = new List<ReceiptLine>();
        foreach (var label in labels)
        {
            lines.Add(new ReceiptTextLine(label.Name, ReceiptAlignment.Center, Bold: true));
            lines.Add(new ReceiptTextLine(label.PriceText, ReceiptAlignment.Center, Bold: true, DoubleSize: true));
            if (label.Code is { } code)
            {
                lines.Add(new ReceiptBarcodeLine(code, label.Symbology));
                lines.Add(new ReceiptQrLine(code));
            }

            lines.Add(new ReceiptTextLine("SKU " + label.Sku, ReceiptAlignment.Center));
            lines.Add(new ReceiptFeedLine(3));
        }

        return new ReceiptDocument(width, lines);
    }
}

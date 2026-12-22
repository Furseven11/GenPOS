using System.Globalization;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Sales;

namespace UniversalPOS.Application.Food;

/// <summary>
/// Lays out a kitchen ticket (Sprint 08e Step 2): station, order and time on top, the items in big text with their add-ons
/// and notes, and a footer saying it is not a sales document. Cancel tickets say CANCEL with the reason. The wording lives
/// here, in the Application layer, like the receipt's.
/// </summary>
public static class KitchenTicketBuilder
{
    public const string Footer = "KITCHEN ORDER - NOT AN INVOICE";
    public const string CancelTitle = "*** CANCEL ***";
    public const string InputTaxNote = "THIS DOCUMENT IS NOT VALID FOR CLAIM OF INPUT TAX";

    public static ReceiptDocument Build(KitchenTicketData data, PaperWidth width)
    {
        ArgumentNullException.ThrowIfNull(data);
        var lines = new List<ReceiptLine>
        {
            new ReceiptTextLine(data.StationName.ToUpperInvariant(), ReceiptAlignment.Center, Bold: true, DoubleSize: true),
        };
        if (data.IsCancel)
        {
            lines.Add(new ReceiptTextLine(CancelTitle, ReceiptAlignment.Center, Bold: true, DoubleSize: true));
        }

        if (data.Reprint)
        {
            lines.Add(new ReceiptTextLine("PRINTED AGAIN", ReceiptAlignment.Center, Bold: true));
        }

        lines.Add(new ReceiptTextLine($"ORDER {data.OrderLabel}", ReceiptAlignment.Left, Bold: true, DoubleSize: true));
        var type = ReceiptBuilder.OrderTypeText(data.OrderType);
        var guests = data.GuestCount > 0 ? $"{data.GuestCount} guest{(data.GuestCount == 1 ? string.Empty : "s")}" : null;
        lines.Add(new ReceiptColumnsLine(string.Join(" · ", new[] { type, guests }.Where(s => s is not null)),
            $"Ticket {data.TicketNumber.ToString(CultureInfo.InvariantCulture)}", Bold: true));
        lines.Add(new ReceiptColumnsLine(data.ServerName, data.LocalTime.ToString("MMM d HH:mm", CultureInfo.InvariantCulture)));
        lines.Add(new ReceiptSeparatorLine('='));
        foreach (var item in data.Lines)
        {
            var qty = item.Quantity.ToString("0.###", CultureInfo.InvariantCulture);
            var unit = string.Equals(item.UnitCode, "ORDER", StringComparison.OrdinalIgnoreCase) ? string.Empty : $" {item.UnitCode}";
            lines.Add(new ReceiptTextLine($"{qty}{unit} x {item.Name}", ReceiptAlignment.Left, Bold: true, DoubleSize: true));
            if (item.ForItem is not null)
            {
                lines.Add(new ReceiptTextLine($"   (for {item.ForItem})"));
            }

            foreach (var addOn in item.AddOns)
            {
                lines.Add(new ReceiptTextLine($"   + {addOn}", ReceiptAlignment.Left, Bold: true));
            }

            if (!string.IsNullOrWhiteSpace(item.Note))
            {
                lines.Add(new ReceiptTextLine($"   * {item.Note}", ReceiptAlignment.Left, Bold: true));
            }
        }

        lines.Add(new ReceiptSeparatorLine('='));
        if (data.IsCancel)
        {
            lines.Add(new ReceiptTextLine($"Reason: {data.Reason}"));
            if (data.ApprovedBy is not null)
            {
                lines.Add(new ReceiptTextLine($"Approved by: {data.ApprovedBy}"));
            }
        }

        lines.Add(new ReceiptTextLine(Footer, ReceiptAlignment.Center, Bold: true));
        lines.Add(new ReceiptTextLine(InputTaxNote, ReceiptAlignment.Center, Bold: true));
        lines.Add(new ReceiptFeedLine(3));
        return new ReceiptDocument(width, lines);
    }
}

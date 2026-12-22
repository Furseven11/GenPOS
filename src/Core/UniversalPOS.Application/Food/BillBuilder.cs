using System.Globalization;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Sales;

namespace UniversalPOS.Application.Food;

/// <summary>
/// Lays out the bill of an open order (Sprint 08e Step 3): the items with add-ons and notes, discounts, service charge and
/// the amount due, marked BILL REPRINT from the second print. A bill is not a sales document: it carries no series number
/// and says so, with the input-tax note. The wording lives here, in the Application layer, like the receipt's.
/// </summary>
public static class BillBuilder
{
    public const string Title = "BILL";
    public const string ReprintTitle = "BILL REPRINT";
    public const string Footer = "BILL - NOT AN INVOICE";

    public static ReceiptDocument Build(BillData data, PaperWidth width)
    {
        ArgumentNullException.ThrowIfNull(data);
        var cart = data.Cart;
        var lines = new List<ReceiptLine>
        {
            new ReceiptTextLine(data.Header.BusinessName, ReceiptAlignment.Center, Bold: true),
        };
        if (!string.IsNullOrWhiteSpace(data.Header.StoreName) && data.Header.StoreName != data.Header.BusinessName)
        {
            lines.Add(new ReceiptTextLine(data.Header.StoreName, ReceiptAlignment.Center));
        }

        if (!string.IsNullOrWhiteSpace(data.Header.Address))
        {
            lines.Add(new ReceiptTextLine(data.Header.Address, ReceiptAlignment.Center));
        }

        lines.Add(new ReceiptTextLine(data.Reprint ? ReprintTitle : Title, ReceiptAlignment.Center, Bold: true, DoubleSize: true));
        lines.Add(new ReceiptTextLine($"ORDER {data.OrderLabel}", ReceiptAlignment.Left, Bold: true));
        var type = ReceiptBuilder.OrderTypeText(data.OrderType);
        var guests = data.GuestCount > 0 ? $"{data.GuestCount} guest{(data.GuestCount == 1 ? string.Empty : "s")}" : null;
        lines.Add(new ReceiptColumnsLine(string.Join(" · ", new[] { type, guests }.Where(s => s is not null)),
            data.LocalTime.ToString("MMM d HH:mm", CultureInfo.InvariantCulture)));
        lines.Add(new ReceiptColumnsLine("Server", data.ServerName));
        if (data.Channel is not null)
        {
            lines.Add(new ReceiptColumnsLine("Channel", data.Channel));
        }

        lines.Add(new ReceiptSeparatorLine());
        foreach (var l in cart.Lines)
        {
            var indent = l.AddOnOf is null ? string.Empty : "  ";
            var name = l.AddOnOf is null ? l.Name : "+ " + l.Name;
            var qty = l.Quantity.ToString("0.###", CultureInfo.InvariantCulture);
            var unit = string.Equals(l.UnitCode, "ORDER", StringComparison.OrdinalIgnoreCase) ? string.Empty : " " + l.UnitCode;
            lines.Add(new ReceiptColumnsLine($"{indent}{qty}{unit} {name}", Amount(l.Gross)));
            if (!string.IsNullOrWhiteSpace(l.Note))
            {
                lines.Add(new ReceiptTextLine($"{indent}  * {l.Note}"));
            }

            if (l.Discount > 0)
            {
                lines.Add(new ReceiptColumnsLine($"{indent}  Less discount", "-" + Amount(l.Discount)));
            }
        }

        lines.Add(new ReceiptSeparatorLine());
        var itemsGross = cart.Lines.Sum(l => l.Gross);
        lines.Add(new ReceiptColumnsLine("Subtotal", Amount(itemsGross)));
        if (cart.LineDiscounts + cart.SaleDiscount > 0)
        {
            lines.Add(new ReceiptColumnsLine("Less discounts", "-" + Amount(cart.LineDiscounts + cart.SaleDiscount)));
        }

        if (cart.VatExemptions > 0)
        {
            lines.Add(new ReceiptColumnsLine("Less VAT (SC/PWD)", "-" + Amount(cart.VatExemptions)));
        }

        if (cart.SpecialDiscounts > 0)
        {
            lines.Add(new ReceiptColumnsLine($"Less {cart.SpecialType} discount", "-" + Amount(cart.SpecialDiscounts)));
        }

        if (data.SpecialLine is not null)
        {
            lines.Add(new ReceiptTextLine("  " + data.SpecialLine));
        }

        if (cart.ServiceCharge > 0)
        {
            lines.Add(new ReceiptColumnsLine(cart.ServiceChargeLabel ?? "Service charge", Amount(cart.ServiceCharge)));
        }

        lines.Add(new ReceiptColumnsLine("AMOUNT DUE", Amount(cart.Total), Bold: true));
        if (data.Paid.Count > 0)
        {
            lines.Add(new ReceiptColumnsLine("Already paid (split bills)", Amount(data.Paid.Sum(p => p.Total))));
        }

        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptTextLine(Footer, ReceiptAlignment.Center, Bold: true));
        lines.Add(new ReceiptTextLine(KitchenTicketBuilder.InputTaxNote, ReceiptAlignment.Center, Bold: true));
        lines.Add(new ReceiptFeedLine(3));
        return new ReceiptDocument(width, lines);
    }

    private static string Amount(decimal a) => a.ToString("#,##0.00", CultureInfo.InvariantCulture);
}

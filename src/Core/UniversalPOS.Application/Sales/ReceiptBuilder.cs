using System.Globalization;
using System.Text;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Sales;

/// <summary>What a receipt shows, gathered from the sale, the business and the store.</summary>
public sealed record ReceiptData(
    string BusinessName,
    string StoreName,
    string? Address,
    Sale Sale,
    string CashierName,
    DateTimeOffset LocalTime,
    string? Footer,
    string? VoidNumber,
    DateTimeOffset? ReprintedAtLocal,
    Customers.CreditReceiptInfo? Credit = null);

/// <summary>
/// Builds the receipt for the paper width. Until the terminal is registered with the BIR (Sprint 06 and later) the
/// receipt carries <see cref="UnregisteredHeader"/> and never the words of a registered receipt.
/// </summary>
public static class ReceiptBuilder
{
    public const string UnregisteredHeader = "NOT AN INVOICE — SYSTEM NOT YET REGISTERED WITH BIR";

    public static int Columns(PaperWidth width) => width == PaperWidth.Mm58 ? 32 : 48;

    public static ReceiptDocument Build(ReceiptData data, PaperWidth width)
    {
        ArgumentNullException.ThrowIfNull(data);
        var s = data.Sale;
        var lines = new List<ReceiptLine>
        {
            new ReceiptTextLine(data.BusinessName, ReceiptAlignment.Center, Bold: true, DoubleSize: true),
            new ReceiptTextLine(data.StoreName, ReceiptAlignment.Center),
        };
        if (!string.IsNullOrWhiteSpace(data.Address))
        {
            lines.Add(new ReceiptTextLine(data.Address, ReceiptAlignment.Center));
        }

        lines.Add(new ReceiptSeparatorLine('='));
        lines.Add(new ReceiptTextLine(UnregisteredHeader, ReceiptAlignment.Center, Bold: true));
        lines.Add(new ReceiptSeparatorLine('='));
        if (data.ReprintedAtLocal is { } reprint)
        {
            lines.Add(new ReceiptTextLine($"REPRINT {Time(reprint)}", ReceiptAlignment.Center, Bold: true));
        }

        if (data.VoidNumber is not null)
        {
            lines.Add(new ReceiptTextLine($"VOIDED ({data.VoidNumber})", ReceiptAlignment.Center, Bold: true));
        }

        lines.Add(new ReceiptColumnsLine("Sale", s.Number));
        lines.Add(new ReceiptColumnsLine("Date", Time(data.LocalTime)));
        lines.Add(new ReceiptColumnsLine("Cashier", data.CashierName));
        if (!string.IsNullOrWhiteSpace(s.CustomerName))
        {
            lines.Add(new ReceiptColumnsLine("Customer", s.CustomerName));
        }

        if (s.PriceMode == PriceMode.WholesaleAll)
        {
            lines.Add(new ReceiptTextLine("WHOLESALE PRICES"));
        }

        lines.Add(new ReceiptSeparatorLine());
        foreach (var l in s.Lines)
        {
            lines.Add(new ReceiptTextLine(l.Name));
            lines.Add(new ReceiptColumnsLine($"  {Qty(l.Quantity.Value)} {l.UnitCode} x {Amount(l.UnitPrice.Amount)}{Mark(l)}", Amount(l.Gross.Amount)));
            if (l.LineDiscount.Amount > 0)
            {
                lines.Add(new ReceiptColumnsLine("  Less discount", "-" + Amount(l.LineDiscount.Amount)));
            }
        }

        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine($"Items: {Qty(s.Lines.Sum(l => l.Quantity.Value))}", string.Empty));
        if (s.SaleDiscount.Amount > 0)
        {
            lines.Add(new ReceiptColumnsLine("Subtotal", Amount(s.GrossTotal.Amount - s.LineDiscounts.Amount)));
            lines.Add(new ReceiptColumnsLine("Sale discount", "-" + Amount(s.SaleDiscount.Amount)));
        }

        lines.Add(new ReceiptColumnsLine("TOTAL", Amount(s.Total.Amount), Bold: true));
        foreach (var p in s.Payments)
        {
            lines.Add(new ReceiptColumnsLine(p.MethodName, Amount(p.Tendered.Amount)));
            if (!string.IsNullOrWhiteSpace(p.Reference))
            {
                lines.Add(new ReceiptTextLine($"  Ref {p.Reference}"));
            }
        }

        lines.Add(new ReceiptColumnsLine("CHANGE", Amount(s.Change.Amount), Bold: true));
        if (data.Credit is { } credit)
        {
            lines.AddRange(Customers.CustomerDocuments.CreditLines(credit));
        }

        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine("VATable sales", Amount(s.VatableSales.Amount)));
        lines.Add(new ReceiptColumnsLine("VAT", Amount(s.VatAmount.Amount)));
        lines.Add(new ReceiptColumnsLine("VAT-exempt sales", Amount(s.VatExemptSales.Amount)));
        lines.Add(new ReceiptColumnsLine("Zero-rated sales", Amount(s.ZeroRatedSales.Amount)));
        if (!string.IsNullOrWhiteSpace(data.Footer))
        {
            lines.Add(new ReceiptSeparatorLine());
            lines.Add(new ReceiptTextLine(data.Footer, ReceiptAlignment.Center));
        }

        lines.Add(new ReceiptTextLine(UnregisteredHeader, ReceiptAlignment.Center));
        lines.Add(new ReceiptFeedLine(3));
        return new ReceiptDocument(width, lines);
    }

    /// <summary>The receipt as plain text lines of the paper's column count (preview and ESC/POS text mode).</summary>
    public static IReadOnlyList<string> ToText(ReceiptDocument receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        var cols = Columns(receipt.PaperWidth);
        var result = new List<string>();
        foreach (var line in receipt.Lines)
        {
            switch (line)
            {
                case ReceiptTextLine t:
                    foreach (var w in Wrap(t.Text, cols))
                    {
                        result.Add(Align(w, cols, t.Alignment));
                    }

                    break;
                case ReceiptColumnsLine c:
                    if (c.Left.Length + c.Right.Length + 1 <= cols)
                    {
                        result.Add(c.Left + new string(' ', cols - c.Left.Length - c.Right.Length) + c.Right);
                    }
                    else
                    {
                        result.AddRange(Wrap(c.Left, cols));
                        if (c.Right.Length > 0)
                        {
                            result.Add(Align(c.Right.Length > cols ? c.Right[..cols] : c.Right, cols, ReceiptAlignment.Right));
                        }
                    }

                    break;
                case ReceiptSeparatorLine sep:
                    result.Add(new string(sep.Character, cols));
                    break;
                case ReceiptFeedLine f:
                    for (var i = 0; i < f.Lines; i++)
                    {
                        result.Add(string.Empty);
                    }

                    break;
                case ReceiptQrLine or ReceiptBarcodeLine:
                    break;
            }
        }

        return result;
    }

    /// <summary>Printers' built-in fonts lack some characters: map them to plain ASCII.</summary>
    public static string ToPrinterAscii(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.Normalize(NormalizationForm.FormD))
        {
            switch (ch)
            {
                case '—' or '–':
                    sb.Append('-');
                    break;
                case '₱':
                    sb.Append('P');
                    break;
                case '×':
                    sb.Append('x');
                    break;
                case '·':
                    sb.Append('.');
                    break;
                default:
                    if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                    {
                        break;
                    }

                    sb.Append(ch < 128 ? ch : '?');
                    break;
            }
        }

        return sb.ToString();
    }

    private static string Mark(SaleLine l) => l.PriceSource switch
    {
        LinePriceSource.Break or LinePriceSource.WholesaleAll => " W",
        LinePriceSource.Override => " *",
        _ => string.Empty,
    };

    private static string Time(DateTimeOffset t) => t.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string Qty(decimal q) => q.ToString("#,##0.###", CultureInfo.InvariantCulture);

    private static string Amount(decimal a) => a.ToString("#,##0.00", CultureInfo.InvariantCulture);

    private static string Align(string text, int cols, ReceiptAlignment alignment)
    {
        if (text.Length >= cols)
        {
            return text;
        }

        return alignment switch
        {
            ReceiptAlignment.Center => new string(' ', (cols - text.Length) / 2) + text,
            ReceiptAlignment.Right => new string(' ', cols - text.Length) + text,
            _ => text,
        };
    }

    private static IEnumerable<string> Wrap(string text, int cols)
    {
        var current = new StringBuilder();
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var w = word;
            while (w.Length > cols)
            {
                if (current.Length > 0)
                {
                    yield return current.ToString();
                    current.Clear();
                }

                yield return w[..cols];
                w = w[cols..];
            }

            if (current.Length > 0 && current.Length + 1 + w.Length > cols)
            {
                yield return current.ToString();
                current.Clear();
            }

            if (current.Length > 0)
            {
                current.Append(' ');
            }

            current.Append(w);
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }
}

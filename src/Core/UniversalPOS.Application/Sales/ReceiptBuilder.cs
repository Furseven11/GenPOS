using System.Globalization;
using System.Text;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Sales;

/// <summary>The beneficiary block of a special-discount sale.</summary>
/// <param name="IdText">The ID as printed: in full on the registered layout (BIR requires it), masked otherwise.</param>
/// <param name="Discount">On a group bill: this beneficiary's part of the special discount.</param>
public sealed record SpecialReceiptInfo(string TypeCode, string TypeName, string IdLabel, string Name, string IdText, string? Tin, decimal? Discount = null);

/// <summary>What a receipt shows, gathered from the sale, the business and the store.</summary>
/// <param name="Registration">The terminal's complete BIR registration in force when the sale was made, else null.</param>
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
    Customers.CreditReceiptInfo? Credit = null,
    TerminalRegistration? Registration = null,
    SpecialReceiptInfo? Special = null,
    string? BuyerTin = null,
    IReadOnlyList<SpecialReceiptInfo>? SpecialGroup = null);

/// <summary>The seller part of every document: the business as registered with the BIR, or the store as set up.</summary>
public sealed record DocumentHeader(string BusinessName, string StoreName, string? Address, TerminalRegistration? Registration)
{
    public bool Registered => Registration is { IsComplete: true };

    /// <summary>False only on a counter registered as non-VAT.</summary>
    public bool ShowsVat => !Registered || Registration!.VatRegistered;
}

/// <summary>
/// Builds receipts and documents for the paper width. Until the terminal's BIR registration is complete, documents carry
/// <see cref="UnregisteredHeader"/> and never the registered title; with it they use the registered layout (RR 7-2024:
/// seller and TIN, document number from the terminal's series, VAT breakdown, buyer, supplier/accreditation/PTU footer).
/// </summary>
public static partial class ReceiptBuilder
{
    public const string UnregisteredHeader = "NOT AN INVOICE — SYSTEM NOT YET REGISTERED WITH BIR";

    /// <summary>Small software credit at the very end of every printout; it never replaces the BIR supplier footer.</summary>
    public static readonly IReadOnlyList<string> SoftwareLines = ["TindahanMate POS", "by Fourseventechnology.com"];

    /// <summary>On every slip that is not a VAT document: voids, returns, cash, service, payment and deposit slips, statements, and
    /// the sales documents of non-VAT sellers (RR 7-2024, RMO 24-2023).</summary>
    public const string NoInputTaxNote = "THIS DOCUMENT IS NOT VALID FOR CLAIM OF INPUT TAX";

    /// <summary>Title of a registered sales document.</summary>
    public const string RegisteredTitle = "INVOICE";

    public static int Columns(PaperWidth width) => width == PaperWidth.Mm58 ? 32 : 48;

    public static ReceiptDocument Build(ReceiptData data, PaperWidth width)
    {
        ArgumentNullException.ThrowIfNull(data);
        var s = data.Sale;
        var header = new DocumentHeader(data.BusinessName, data.StoreName, data.Address, data.Registration);
        var reg = header.Registered ? data.Registration : null;
        var lines = new List<ReceiptLine>();
        Header(lines, header, reg is null ? null : s.ChargedAmount > Money.Zero ? "CHARGE " + RegisteredTitle : "CASH " + RegisteredTitle);
        if (reg is not null && SaleTaxWord(s, reg) is { } taxWord)
        {
            lines.Add(new ReceiptTextLine(taxWord, ReceiptAlignment.Center, Bold: true));
        }

        if (data.ReprintedAtLocal is { } reprint)
        {
            lines.Add(new ReceiptTextLine($"REPRINT {Time(reprint)}", ReceiptAlignment.Center, Bold: true));
        }

        if (data.VoidNumber is not null)
        {
            lines.Add(new ReceiptTextLine($"VOIDED ({data.VoidNumber})", ReceiptAlignment.Center, Bold: true));
        }

        if (s.InvoiceNumber is not null)
        {
            lines.Add(new ReceiptColumnsLine(reg is null ? "Ref No." : "Invoice No.",
                s.InvoiceNumber, Bold: true));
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

        if (OrderTypeText(s.OrderType) is { } orderType)
        {
            lines.Add(new ReceiptTextLine(orderType, ReceiptAlignment.Center, Bold: true));
        }

        if (ChannelText(s.ChannelName, s.ChannelOrderId) is { } channel)
        {
            lines.Add(new ReceiptColumnsLine("Channel", channel));
        }

        if (s.OrderCode is not null)
        {
            lines.Add(new ReceiptTextLine("YOUR ORDER NUMBER", ReceiptAlignment.Center));
            lines.Add(new ReceiptTextLine(s.OrderCode, ReceiptAlignment.Center, Bold: true, DoubleSize: true));
        }

        // A registered VAT seller marks the exempt and zero-rated items of a mixed sale.
        var mixed = reg is { VatRegistered: true } && SaleTaxWord(s, reg) is null && s.Lines.Any(l => TaxMark(l).Length > 0);
        string Marks(SaleLine l) => mixed ? Mark(l) + TaxMark(l) : Mark(l);
        lines.Add(new ReceiptSeparatorLine());
        foreach (var l in s.Lines)
        {
            // Add-ons and set-meal choices print indented under their item ("  + Garlic rice").
            var indent = l.ParentLineNumber is null ? string.Empty : "  ";
            if (l.PriceSource == LinePriceSource.ServiceCharge)
            {
                lines.Add(new ReceiptColumnsLine(l.Name + Marks(l), Amount(l.Gross.Amount)));
                continue;
            }

            lines.Add(new ReceiptTextLine(indent + (l.ParentLineNumber is null ? l.Name : "+ " + l.Name)));
            if (l.MealName is not null)
            {
                lines.Add(new ReceiptTextLine($"{indent}  {l.MealName}"));
            }

            if (l.Note is not null)
            {
                lines.Add(new ReceiptTextLine($"{indent}  * {l.Note}"));
            }

            lines.AddRange(Gadgets.GadgetDocuments.UnitLines(l.Serials, l.Warranty, DateOnly.FromDateTime(data.LocalTime.DateTime)));

            lines.Add(new ReceiptColumnsLine($"{indent}  {(l.BundleSize is { } size ? Bundle(l, size.Value) : $"{Qty(l.Quantity.Value)} {l.UnitCode} x {Amount(l.UnitPrice.Amount)}")}{Marks(l)}",
                Amount(l.Gross.Amount)));
            if (l.LineDiscount.Amount > 0)
            {
                lines.Add(new ReceiptColumnsLine("  Less discount", "-" + Amount(l.LineDiscount.Amount)));
            }

            if (l.VatExemption.Amount > 0)
            {
                lines.Add(new ReceiptColumnsLine("  Less VAT (exempt)", "-" + Amount(l.VatExemption.Amount)));
            }

            if (l.SpecialDiscount.Amount > 0)
            {
                var label = l.SpecialKind == SpecialDiscountKind.Bnpc ? $"  Less {s.SpecialDiscountType} BNPC disc." : $"  Less {s.SpecialDiscountType} discount";
                if (l.SpecialShare < 1m)
                {
                    label += $" ({Qty(l.SpecialShare * 100m)}%)";
                }

                lines.Add(new ReceiptColumnsLine(label, "-" + Amount(l.SpecialDiscount.Amount)));
            }
        }

        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine($"Items: {Qty(s.Lines.Where(l => l.PriceSource != LinePriceSource.ServiceCharge).Sum(l => l.Quantity.Value))}",
            string.Empty));
        if (s.SaleDiscount.Amount > 0 || s.SpecialDiscounts.Amount > 0)
        {
            lines.Add(new ReceiptColumnsLine("Total sales (VAT incl.)", Amount(s.GrossTotal.Amount)));
            if (s.LineDiscounts.Amount + s.SaleDiscount.Amount > 0)
            {
                lines.Add(new ReceiptColumnsLine("Less discounts", "-" + Amount(s.LineDiscounts.Amount + s.SaleDiscount.Amount)));
            }

            if (s.VatExemptions.Amount > 0)
            {
                lines.Add(new ReceiptColumnsLine("Less VAT (SC/PWD)", "-" + Amount(s.VatExemptions.Amount)));
            }

            if (s.SpecialDiscounts.Amount > 0)
            {
                lines.Add(new ReceiptColumnsLine($"Less {s.SpecialDiscountType} discount", "-" + Amount(s.SpecialDiscounts.Amount)));
            }
        }

        if (reg is not null)
        {
            // Creditable withholding tax (RMC 112-2026). The counter takes none off, so the line prints zero.
            lines.Add(new ReceiptColumnsLine("Less: Withholding Tax", Amount(0m)));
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
        if (reg is null || reg.VatRegistered)
        {
            lines.Add(new ReceiptColumnsLine("VATable sales", Amount(s.VatableSales.Amount)));
            lines.Add(new ReceiptColumnsLine("VAT", Amount(s.VatAmount.Amount)));
            lines.Add(new ReceiptColumnsLine("VAT-exempt sales", Amount(s.VatExemptSales.Amount)));
            lines.Add(new ReceiptColumnsLine("Zero-rated sales", Amount(s.ZeroRatedSales.Amount)));
            if (mixed)
            {
                lines.Add(new ReceiptTextLine("E = VAT-exempt item, Z = zero-rated item"));
            }
        }
        else
        {
            var (subject, exempt) = NonVatSplit(s, reg);
            lines.Add(new ReceiptColumnsLine("Sales subject to percentage tax", Amount(subject)));
            lines.Add(new ReceiptColumnsLine("Exempt sales", Amount(exempt)));
        }

        if (data.SpecialGroup is { Count: > 0 } group)
        {
            lines.Add(new ReceiptSeparatorLine());
            lines.Add(new ReceiptColumnsLine($"{group[0].TypeName} ({group.Count})", string.Empty, Bold: true));
            if (s.SpecialSplit == GroupSplit.ProRata)
            {
                lines.Add(new ReceiptTextLine($"Pro-rata: {group.Count} of {s.SpecialDiners} diners"));
            }
            else
            {
                lines.Add(new ReceiptTextLine("Discount on the items each one ate"));
            }

            foreach (var person in group)
            {
                lines.Add(new ReceiptFeedLine(1));
                lines.Add(new ReceiptColumnsLine("Name", person.Name));
                lines.Add(new ReceiptColumnsLine(person.IdLabel, person.IdText));
                if (!string.IsNullOrWhiteSpace(person.Tin))
                {
                    lines.Add(new ReceiptColumnsLine("TIN", person.Tin));
                }

                if (person.Discount is { } d)
                {
                    lines.Add(new ReceiptColumnsLine("Discount", Amount(d)));
                }

                lines.Add(new ReceiptFeedLine(1));
                lines.Add(new ReceiptColumnsLine("Signature", "____________________"));
            }
        }
        else if (data.Special is { } sp)
        {
            lines.Add(new ReceiptSeparatorLine());
            lines.Add(new ReceiptColumnsLine(sp.TypeName, string.Empty, Bold: true));
            lines.Add(new ReceiptColumnsLine("Name", sp.Name));
            lines.Add(new ReceiptColumnsLine(sp.IdLabel, sp.IdText));
            if (!string.IsNullOrWhiteSpace(sp.Tin))
            {
                lines.Add(new ReceiptColumnsLine("TIN", sp.Tin));
            }

            lines.Add(new ReceiptFeedLine(1));
            lines.Add(new ReceiptColumnsLine("Signature", "____________________"));
        }

        if (!string.IsNullOrWhiteSpace(s.BuyerName) || !string.IsNullOrWhiteSpace(s.BuyerAddress) || !string.IsNullOrWhiteSpace(data.BuyerTin))
        {
            lines.Add(new ReceiptSeparatorLine());
            lines.Add(new ReceiptColumnsLine("Sold to", s.BuyerName ?? string.Empty));
            if (!string.IsNullOrWhiteSpace(s.BuyerAddress))
            {
                lines.Add(new ReceiptTextLine("Address: " + s.BuyerAddress));
            }

            if (!string.IsNullOrWhiteSpace(data.BuyerTin))
            {
                lines.Add(new ReceiptColumnsLine("TIN", data.BuyerTin));
            }
        }

        if (!string.IsNullOrWhiteSpace(data.Footer))
        {
            lines.Add(new ReceiptSeparatorLine());
            lines.Add(new ReceiptTextLine(data.Footer, ReceiptAlignment.Center));
        }

        if (reg is { VatRegistered: false })
        {
            lines.Add(new ReceiptSeparatorLine());
            NoInputTax(lines);
        }

        Footer(lines, header);
        return new ReceiptDocument(width, lines);
    }

    /// <summary>The bold "not valid for claim of input tax" line.</summary>
    internal static void NoInputTax(List<ReceiptLine> lines) =>
        lines.Add(new ReceiptTextLine(NoInputTaxNote, ReceiptAlignment.Center, Bold: true));

    /// <summary>
    /// A non-VAT seller's sale: the part subject to percentage tax and the exempt part. Everything is exempt when the seller pays
    /// no percentage tax. VAT worked out before the counter was registered as non-VAT counts as part of the price.
    /// </summary>
    internal static (decimal Subject, decimal Exempt) NonVatSplit(Sale s, TerminalRegistration reg)
    {
        var subject = s.VatableSales.Amount + s.VatAmount.Amount + s.ZeroRatedSales.Amount;
        return reg.PercentageTax ? (subject, s.VatExemptSales.Amount) : (0m, subject + s.VatExemptSales.Amount);
    }

    /// <summary>The word the BIR wants on a sale that is wholly exempt or zero-rated; null for an ordinary or mixed sale.</summary>
    private static string? SaleTaxWord(Sale s, TerminalRegistration reg)
    {
        if (!reg.VatRegistered)
        {
            var (subject, exempt) = NonVatSplit(s, reg);
            return subject == 0m && exempt > 0m ? "EXEMPT" : null;
        }

        if (s.VatableSales.Amount != 0m || s.VatAmount.Amount != 0m)
        {
            return null;
        }

        return (s.VatExemptSales.Amount, s.ZeroRatedSales.Amount) switch
        {
            ( > 0m, 0m) => "VAT-EXEMPT SALE",
            (0m, > 0m) => "ZERO-RATED SALE",
            _ => null,
        };
    }

    private static string TaxMark(SaleLine l) => l.TaxKind switch
    {
        TaxKind.VatExempt => " E",
        TaxKind.ZeroRated => " Z",
        _ => l.VatExemption.Amount > 0 ? " E" : string.Empty,
    };

    /// <summary>Seller block and title. <paramref name="registeredTitle"/> is used only on the registered layout.</summary>
    internal static void Header(List<ReceiptLine> lines, DocumentHeader header, string? registeredTitle)
    {
        if (header.Registered && header.Registration is { } r)
        {
            lines.Add(new ReceiptTextLine(r.SellerName, ReceiptAlignment.Center, Bold: true, DoubleSize: true));
            if (!string.IsNullOrWhiteSpace(r.BusinessStyle))
            {
                lines.Add(new ReceiptTextLine(r.BusinessStyle, ReceiptAlignment.Center));
            }

            lines.Add(new ReceiptTextLine(r.SellerAddress, ReceiptAlignment.Center));
            lines.Add(new ReceiptTextLine((r.VatRegistered ? "VAT REG TIN " : "NON-VAT REG TIN ") + r.Tin, ReceiptAlignment.Center));
            lines.Add(new ReceiptTextLine($"MIN {r.Min}  SN {r.SerialNumber}", ReceiptAlignment.Center));
            lines.Add(new ReceiptSeparatorLine('='));
            lines.Add(new ReceiptTextLine(registeredTitle ?? RegisteredTitle, ReceiptAlignment.Center, Bold: true, DoubleSize: true));
            lines.Add(new ReceiptSeparatorLine('='));
            return;
        }

        lines.Add(new ReceiptTextLine(header.BusinessName, ReceiptAlignment.Center, Bold: true, DoubleSize: true));
        lines.Add(new ReceiptTextLine(header.StoreName, ReceiptAlignment.Center));
        if (!string.IsNullOrWhiteSpace(header.Address))
        {
            lines.Add(new ReceiptTextLine(header.Address, ReceiptAlignment.Center));
        }

        lines.Add(new ReceiptSeparatorLine('='));
        lines.Add(new ReceiptTextLine(UnregisteredHeader, ReceiptAlignment.Center, Bold: true));
        lines.Add(new ReceiptSeparatorLine('='));
    }

    /// <summary>Supplier, accreditation and PTU block (registered), or the "not registered" line again.</summary>
    internal static void Footer(List<ReceiptLine> lines, DocumentHeader header)
    {
        if (header.Registered && header.Registration is { } r)
        {
            lines.Add(new ReceiptSeparatorLine());
            lines.Add(new ReceiptTextLine(r.SupplierName, ReceiptAlignment.Center));
            lines.Add(new ReceiptTextLine(r.SupplierAddress, ReceiptAlignment.Center));
            lines.Add(new ReceiptTextLine("TIN " + r.SupplierTin, ReceiptAlignment.Center));
            lines.Add(new ReceiptTextLine("Accreditation No. " + r.AccreditationNumber, ReceiptAlignment.Center));
            if (r.AccreditationValidFrom is { } from)
            {
                lines.Add(new ReceiptTextLine("Date issued " + Day(from) + (r.AccreditationValidUntil is { } until ? " valid until " + Day(until) : string.Empty),
                    ReceiptAlignment.Center));
            }

            lines.Add(new ReceiptTextLine("PTU No. " + r.PtuNumber, ReceiptAlignment.Center));
            if (r.PtuDate is { } ptu)
            {
                lines.Add(new ReceiptTextLine("Date issued " + Day(ptu), ReceiptAlignment.Center));
            }

            if (!string.IsNullOrWhiteSpace(r.FooterText))
            {
                lines.Add(new ReceiptTextLine(r.FooterText, ReceiptAlignment.Center));
            }
        }
        else
        {
            lines.Add(new ReceiptTextLine(UnregisteredHeader, ReceiptAlignment.Center));
        }

        lines.Add(new ReceiptFeedLine(1));
        foreach (var software in SoftwareLines)
        {
            lines.Add(new ReceiptTextLine(software, ReceiptAlignment.Center));
        }

        lines.Add(new ReceiptFeedLine(3));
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

    /// <summary>"GrabFood #GF-123": a delivery channel and the app's order number (Sprint 08e Step 4); null when none.</summary>
    public static string? ChannelText(string? channel, string? orderId) =>
        channel is null ? null : orderId is null ? channel : $"{channel} #{orderId}";

    /// <summary>"DINE-IN", "TAKE-OUT" or "DELIVERY" for a food order; null for an ordinary store sale.</summary>
    public static string? OrderTypeText(OrderType type) => type switch
    {
        OrderType.DineIn => "DINE-IN",
        OrderType.TakeOut => "TAKE-OUT",
        OrderType.Delivery => "DELIVERY",
        _ => null,
    };

    private static string Mark(SaleLine l) => l.PriceSource switch
    {
        LinePriceSource.Break or LinePriceSource.WholesaleAll => " W",
        LinePriceSource.Override => " *",
        _ => string.Empty,
    } + (l.SpecialKind is null ? string.Empty : " S");

    /// <summary>"25 KG promo", or "2 x 50 KG promo @2,030.00" (docs/SPRINT-50.md).</summary>
    private static string Bundle(SaleLine l, decimal size)
    {
        var sets = l.Quantity.Value / size;
        return sets == 1 ? $"{Qty(size)} {l.UnitCode} promo" : $"{Qty(sets)} x {Qty(size)} {l.UnitCode} promo @{Amount(l.Gross.Amount / sets)}";
    }

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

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

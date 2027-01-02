using System.Globalization;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Cash;
using UniversalPOS.Domain.Cash;

namespace UniversalPOS.Application.Sales;

/// <summary>A cash in, cash out or no-sale slip as printed.</summary>
public sealed record CashSlipData(DocumentHeader Header, string Title, string Number, long ShiftNumber, string Reason, decimal Amount, string? Note,
    string UserName, string? ApprovedByName, DateTimeOffset LocalTime);

public static partial class ReceiptBuilder
{
    public static ReceiptDocument BuildCashSlip(CashSlipData data, PaperWidth width)
    {
        ArgumentNullException.ThrowIfNull(data);
        var lines = new List<ReceiptLine>();
        Header(lines, data.Header, data.Title);
        if (!data.Header.Registered)
        {
            lines.Add(new ReceiptTextLine(data.Title, ReceiptAlignment.Center, Bold: true, DoubleSize: true));
        }

        lines.Add(new ReceiptColumnsLine("Slip No.", data.Number, Bold: true));
        lines.Add(new ReceiptColumnsLine("Date", Time(data.LocalTime)));
        lines.Add(new ReceiptColumnsLine("Shift", data.ShiftNumber.ToString(CultureInfo.InvariantCulture)));
        lines.Add(new ReceiptColumnsLine("Reason", data.Reason));
        if (data.Amount != 0)
        {
            lines.Add(new ReceiptColumnsLine("AMOUNT", Amount(Math.Abs(data.Amount)), Bold: true));
        }

        if (!string.IsNullOrWhiteSpace(data.Note))
        {
            lines.Add(new ReceiptTextLine("Note: " + data.Note));
        }

        lines.Add(new ReceiptColumnsLine("By", data.UserName));
        if (data.ApprovedByName is not null)
        {
            lines.Add(new ReceiptColumnsLine("Approved by", data.ApprovedByName));
        }

        lines.Add(new ReceiptFeedLine(1));
        lines.Add(new ReceiptColumnsLine("Signature", "____________________"));
        NoInputTax(lines);
        lines.Add(new ReceiptFeedLine(3));
        return new ReceiptDocument(width, lines);
    }

    /// <summary>X-reading (shift) or Z-reading (end of day) as printed.</summary>
    public static ReceiptDocument BuildReading(DocumentHeader header, ReadingTotals t, PaperWidth width, DateTimeOffset? reprintedAtLocal = null)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(t);
        var title = t.Type == ReadingType.Z ? "Z-READING" : t.SoFar ? "X-READING (SO FAR)" : "X-READING";
        var lines = new List<ReceiptLine>();
        Header(lines, header, title);
        if (!header.Registered)
        {
            lines.Add(new ReceiptTextLine(title, ReceiptAlignment.Center, Bold: true, DoubleSize: true));
        }

        Reprint(lines, reprintedAtLocal);
        lines.Add(new ReceiptColumnsLine("Reading No.", t.Number, Bold: true));
        if (t.ZCounter is { } z)
        {
            lines.Add(new ReceiptColumnsLine("Z-counter", z.ToString(CultureInfo.InvariantCulture)));
            lines.Add(new ReceiptColumnsLine("Reset counter", "0"));
        }

        if (t.ShiftNumber is { } shift)
        {
            lines.Add(new ReceiptColumnsLine("Shift", shift.ToString(CultureInfo.InvariantCulture)));
        }

        lines.Add(new ReceiptColumnsLine("Business date", t.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        lines.Add(new ReceiptColumnsLine("From", Time(t.FromLocal)));
        lines.Add(new ReceiptColumnsLine("To", Time(t.ToLocal)));
        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine("Beg. sale no.", t.FirstSale ?? "-"));
        lines.Add(new ReceiptColumnsLine("End. sale no.", t.LastSale ?? "-"));
        lines.Add(new ReceiptColumnsLine("Beg. void no.", t.FirstVoid ?? "-"));
        lines.Add(new ReceiptColumnsLine("End. void no.", t.LastVoid ?? "-"));
        lines.Add(new ReceiptColumnsLine("Beg. return no.", t.FirstReturn ?? "-"));
        lines.Add(new ReceiptColumnsLine("End. return no.", t.LastReturn ?? "-"));
        if (t.PreviousGrandTotal is { } previous && t.PresentGrandTotal is { } present)
        {
            lines.Add(new ReceiptSeparatorLine());
            lines.Add(new ReceiptColumnsLine("Previous grand total", Amount(previous)));
            lines.Add(new ReceiptColumnsLine("Present grand total", Amount(present), Bold: true));
        }

        if (t.Bir is { } bir)
        {
            SalesBreakdown(lines, header, t, bir);
        }
        else
        {
            OldBreakdown(lines, t);
        }

        if (t.OrderTypes is { Count: > 0 } types)
        {
            lines.Add(new ReceiptSeparatorLine());
            lines.Add(new ReceiptTextLine("BY ORDER TYPE (NO VOIDS)", Bold: true));
            foreach (var o in types)
            {
                lines.Add(new ReceiptColumnsLine($"{o.Name} ({o.Count})", Amount(o.Amount)));
            }

            foreach (var c in t.Channels ?? [])
            {
                lines.Add(new ReceiptColumnsLine($"  {c.Name} ({c.Count})", Amount(c.Amount)));
                if (c.Commission != 0)
                {
                    lines.Add(new ReceiptColumnsLine("    commission", Amount(c.Commission)));
                }
            }

            if (t.Guests > 0)
            {
                lines.Add(new ReceiptColumnsLine("Guests", t.Guests.ToString(CultureInfo.InvariantCulture)));
            }

            if (t.ServiceCharge != 0)
            {
                lines.Add(new ReceiptColumnsLine("Service charge", Amount(t.ServiceCharge)));
            }
        }

        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptTextLine("BY PAYMENT METHOD", Bold: true));
        foreach (var m in t.Methods)
        {
            lines.Add(new ReceiptColumnsLine(m.Name, Amount(m.Sales - m.Refunds + m.Collections)));
            if (m.Refunds != 0)
            {
                lines.Add(new ReceiptColumnsLine("  refunds/voids", Amount(-m.Refunds)));
            }

            if (m.Collections != 0)
            {
                lines.Add(new ReceiptColumnsLine("  utang collected", Amount(m.Collections)));
            }
        }

        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptTextLine("CASH DRAWER", Bold: true));
        if (t.Type == ReadingType.X)
        {
            lines.Add(new ReceiptColumnsLine("Starting cash", Amount(t.StartingFund)));
        }

        lines.Add(new ReceiptColumnsLine("Cash in", Amount(t.CashIn)));
        lines.Add(new ReceiptColumnsLine("Cash out", Amount(t.CashOut)));
        foreach (var c in t.CashMoves)
        {
            lines.Add(new ReceiptColumnsLine($"  {c.Number} {c.Reason}", Amount(c.Amount)));
        }

        if (t.ServicesIn != 0 || t.ServicesOut != 0)
        {
            lines.Add(new ReceiptColumnsLine("Services cash in", Amount(t.ServicesIn)));
            lines.Add(new ReceiptColumnsLine("Services cash out", Amount(t.ServicesOut)));
        }

        lines.Add(new ReceiptColumnsLine("Drawer opened, no sale", t.NoSaleCount.ToString(CultureInfo.InvariantCulture)));
        if (t.Expected is { } expected)
        {
            lines.Add(new ReceiptColumnsLine("Expected cash", Amount(expected), Bold: true));
        }

        if (t.Counted is { } counted)
        {
            lines.Add(new ReceiptColumnsLine("Counted cash", Amount(counted)));
        }

        if (t.OverShort is { } overShort)
        {
            lines.Add(new ReceiptColumnsLine(overShort < 0 ? "SHORT" : "OVER", Amount(Math.Abs(overShort)), Bold: true));
            if (!string.IsNullOrWhiteSpace(t.OverShortReason))
            {
                lines.Add(new ReceiptTextLine("Reason: " + t.OverShortReason));
            }
        }

        if (t.Shifts.Count > 0)
        {
            lines.Add(new ReceiptSeparatorLine());
            lines.Add(new ReceiptTextLine("SHIFTS", Bold: true));
            foreach (var s in t.Shifts)
            {
                lines.Add(new ReceiptColumnsLine($"#{s.Number} {s.OpenedBy}", s.OverShort == 0 ? "exact" : (s.OverShort < 0 ? "short " : "over ") +
                    Amount(Math.Abs(s.OverShort))));
            }
        }

        if (t.Cashiers.Count > 0)
        {
            lines.Add(new ReceiptSeparatorLine());
            lines.Add(new ReceiptTextLine("BY CASHIER", Bold: true));
            foreach (var c in t.Cashiers)
            {
                lines.Add(new ReceiptColumnsLine($"{c.Name} ({c.Sales})", Amount(c.Net)));
            }
        }

        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine("Prepared by", t.PreparedBy));
        if (t.ApprovedBy is not null)
        {
            lines.Add(new ReceiptColumnsLine("Approved by", t.ApprovedBy));
        }

        Footer(lines, header);
        return new ReceiptDocument(width, lines);
    }

    /// <summary>The layout of readings taken before 0.50.0, so their reprints stay the same.</summary>
    private static void OldBreakdown(List<ReceiptLine> lines, ReadingTotals t)
    {
        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine("Gross sales", Amount(t.Gross)));
        lines.Add(new ReceiptColumnsLine("Less regular discounts", Amount(t.RegularDiscounts)));
        lines.Add(new ReceiptColumnsLine("Less SC/PWD/special disc.", Amount(t.SpecialDiscounts)));
        lines.Add(new ReceiptColumnsLine("Less VAT exemptions", Amount(t.VatExemptions)));
        lines.Add(new ReceiptColumnsLine("NET SALES", Amount(t.Net), Bold: true));
        lines.Add(new ReceiptColumnsLine("Voids", $"{Amount(t.Voids)} ({t.VoidCount})"));
        lines.Add(new ReceiptColumnsLine("Returns / refunds", $"{Amount(t.Returns)} ({t.ReturnCount})"));
        lines.Add(new ReceiptColumnsLine("Sales count", t.SalesCount.ToString(CultureInfo.InvariantCulture)));
        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine("VATable sales", Amount(t.VatableSales)));
        lines.Add(new ReceiptColumnsLine("VAT amount", Amount(t.Vat)));
        lines.Add(new ReceiptColumnsLine("VAT-exempt sales", Amount(t.VatExemptSales)));
        lines.Add(new ReceiptColumnsLine("Zero-rated sales", Amount(t.ZeroRatedSales)));
    }

    /// <summary>Discounts per type, VAT adjustments and net sales after voids and returns (RMO 24-2023).</summary>
    private static void SalesBreakdown(List<ReceiptLine> lines, DocumentHeader header, ReadingTotals t, ReadingBreakdown b)
    {
        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine("Sales count", t.SalesCount.ToString(CultureInfo.InvariantCulture)));
        lines.Add(new ReceiptColumnsLine("Gross sales", Amount(t.Gross)));
        lines.Add(new ReceiptTextLine("LESS DISCOUNTS", Bold: true));
        foreach (var s in b.Specials)
        {
            lines.Add(new ReceiptColumnsLine($"  {s.Name} ({s.Count})", Amount(s.Discount)));
        }

        lines.Add(new ReceiptColumnsLine("  Regular discounts", Amount(t.RegularDiscounts)));
        lines.Add(new ReceiptColumnsLine($"Less voids ({t.VoidCount})", Amount(t.Voids)));
        lines.Add(new ReceiptColumnsLine($"Less returns ({t.ReturnCount})", Amount(t.Returns)));
        if (header.ShowsVat)
        {
            lines.Add(new ReceiptTextLine("VAT ADJUSTMENTS", Bold: true));
            foreach (var s in b.Specials.Where(s => s.VatExemption != 0 || s.Code is "SC" or "PWD"))
            {
                lines.Add(new ReceiptColumnsLine($"  {s.Name} VAT", Amount(s.VatExemption)));
            }

            lines.Add(new ReceiptColumnsLine("  VAT on voids", Amount(b.Voids.Vat)));
            lines.Add(new ReceiptColumnsLine("  VAT on returns", Amount(b.Returns.Vat)));
        }

        lines.Add(new ReceiptColumnsLine("NET SALES", Amount(t.Net - t.Voids - t.Returns), Bold: true));
        lines.Add(new ReceiptTextLine(header.ShowsVat ? "(after voids and returns, VAT included)" : "(after voids and returns)"));
        lines.Add(new ReceiptSeparatorLine());
        var vatable = t.VatableSales - b.Voids.Vatable - b.Returns.Vatable;
        var vat = t.Vat - b.Voids.Vat - b.Returns.Vat;
        var exempt = t.VatExemptSales - b.Voids.Exempt - b.Returns.Exempt;
        var zero = t.ZeroRatedSales - b.Voids.ZeroRated - b.Returns.ZeroRated;
        if (header.ShowsVat)
        {
            lines.Add(new ReceiptColumnsLine("VATable sales", Amount(vatable)));
            lines.Add(new ReceiptColumnsLine("VAT amount", Amount(vat)));
            lines.Add(new ReceiptColumnsLine("VAT-exempt sales", Amount(exempt)));
            lines.Add(new ReceiptColumnsLine("Zero-rated sales", Amount(zero)));
            return;
        }

        var subject = vatable + vat + zero;
        var pays = header.Registration!.PercentageTax;
        lines.Add(new ReceiptColumnsLine("Sales subject to percentage tax", Amount(pays ? subject : 0m)));
        lines.Add(new ReceiptColumnsLine("Exempt sales", Amount(pays ? exempt : subject + exempt)));
    }
}

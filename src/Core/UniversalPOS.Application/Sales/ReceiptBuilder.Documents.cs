using System.Globalization;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Sales;

/// <summary>A void as printed: the void series number and the original sale.</summary>
public sealed record VoidDocumentData(DocumentHeader Header, SaleVoid Void, Sale Sale, string CashierName, string? ApprovedByName,
    DateTimeOffset LocalTime, DateTimeOffset? ReprintedAtLocal = null);

/// <summary>A return as printed: the return series number, the original invoice, items and the refund.</summary>
public sealed record ReturnDocumentData(DocumentHeader Header, SaleReturn Return, string CashierName, string? ApprovedByName,
    DateTimeOffset LocalTime, decimal? CustomerBalance = null, DateTimeOffset? ReprintedAtLocal = null);

public static partial class ReceiptBuilder
{
    public static ReceiptDocument BuildVoid(VoidDocumentData data, PaperWidth width)
    {
        ArgumentNullException.ThrowIfNull(data);
        var v = data.Void;
        var lines = new List<ReceiptLine>();
        Header(lines, data.Header, "VOID");
        if (!data.Header.Registered)
        {
            lines.Add(new ReceiptTextLine("VOID", ReceiptAlignment.Center, Bold: true, DoubleSize: true));
        }

        Reprint(lines, data.ReprintedAtLocal);
        lines.Add(new ReceiptColumnsLine("Void No.", v.SeriesNumber ?? v.Number, Bold: true));
        lines.Add(new ReceiptColumnsLine("Ref", v.Number));
        lines.Add(new ReceiptColumnsLine("Date", Time(data.LocalTime)));
        lines.Add(new ReceiptColumnsLine(data.Header.Registered ? "Orig. Invoice No." : "Orig. Ref No.", data.Sale.InvoiceNumber ?? "-"));
        lines.Add(new ReceiptColumnsLine("Orig. sale", data.Sale.Number));
        lines.Add(new ReceiptSeparatorLine());
        foreach (var l in data.Sale.Lines)
        {
            lines.Add(new ReceiptColumnsLine($"{Qty(l.Quantity.Value)} {l.UnitCode} {l.Name}", Amount(l.Net.Amount)));
        }

        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine("VOIDED AMOUNT", Amount(data.Sale.Total.Amount), Bold: true));
        if (data.Header.ShowsVat)
        {
            lines.Add(new ReceiptColumnsLine("VAT", Amount(data.Sale.VatAmount.Amount)));
        }

        lines.Add(new ReceiptTextLine("Reason: " + v.Reason));
        lines.Add(new ReceiptColumnsLine("Cashier", data.CashierName));
        if (data.ApprovedByName is not null)
        {
            lines.Add(new ReceiptColumnsLine("Approved by", data.ApprovedByName));
        }

        lines.Add(new ReceiptSeparatorLine());
        NoInputTax(lines);
        Footer(lines, data.Header);
        return new ReceiptDocument(width, lines);
    }

    public static ReceiptDocument BuildReturn(ReturnDocumentData data, PaperWidth width)
    {
        ArgumentNullException.ThrowIfNull(data);
        var r = data.Return;
        var lines = new List<ReceiptLine>();
        Header(lines, data.Header, "RETURN / REFUND");
        if (!data.Header.Registered)
        {
            lines.Add(new ReceiptTextLine("RETURN / REFUND", ReceiptAlignment.Center, Bold: true, DoubleSize: true));
        }

        Reprint(lines, data.ReprintedAtLocal);
        lines.Add(new ReceiptColumnsLine("Return No.", r.SeriesNumber ?? r.Number, Bold: true));
        lines.Add(new ReceiptColumnsLine("Ref", r.Number));
        lines.Add(new ReceiptColumnsLine("Date", Time(data.LocalTime)));
        lines.Add(new ReceiptColumnsLine(data.Header.Registered ? "Orig. Invoice No." : "Orig. Ref No.", r.OriginalInvoiceNumber ?? "-"));
        lines.Add(new ReceiptColumnsLine("Orig. sale", r.SaleNumber));
        lines.Add(new ReceiptSeparatorLine());
        foreach (var l in r.Lines)
        {
            lines.Add(new ReceiptTextLine(l.Name));
            lines.Add(new ReceiptColumnsLine($"  {Qty(l.Quantity.Value)} {l.UnitCode}{(l.Restock ? string.Empty : " (not restocked)")}",
                Amount(l.Amount.Amount)));
        }

        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine("REFUND", Amount(r.Total.Amount), Bold: true));
        if (data.Header.ShowsVat)
        {
            lines.Add(new ReceiptColumnsLine("VAT", Amount(r.VatAmount.Amount)));
        }

        lines.Add(new ReceiptColumnsLine("Refunded by", r.RefundMethodName));
        if (data.CustomerBalance is { } balance)
        {
            lines.Add(new ReceiptColumnsLine("Account balance", Amount(balance)));
        }

        lines.Add(new ReceiptTextLine("Reason: " + r.Reason));
        lines.Add(new ReceiptColumnsLine("Cashier", data.CashierName));
        if (data.ApprovedByName is not null)
        {
            lines.Add(new ReceiptColumnsLine("Approved by", data.ApprovedByName));
        }

        lines.Add(new ReceiptFeedLine(1));
        lines.Add(new ReceiptColumnsLine("Received by", "____________________"));
        lines.Add(new ReceiptSeparatorLine());
        NoInputTax(lines);
        Footer(lines, data.Header);
        return new ReceiptDocument(width, lines);
    }

    /// <summary>The document as it is kept in the e-journal: 48-column text, one printed line per line.</summary>
    public static string JournalText(ReceiptDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return string.Join('\n', ToText(document with { PaperWidth = PaperWidth.Mm80 }).Select(l => l.TrimEnd())).TrimEnd('\n');
    }

    private static void Reprint(List<ReceiptLine> lines, DateTimeOffset? at)
    {
        if (at is { } reprint)
        {
            lines.Add(new ReceiptTextLine($"REPRINT {reprint.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}", ReceiptAlignment.Center,
                Bold: true));
        }
    }
}

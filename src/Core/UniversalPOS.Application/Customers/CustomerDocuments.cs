using System.Globalization;
using System.Text;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Customers;

namespace UniversalPOS.Application.Customers;

public sealed record PaymentSlipData(
    string BusinessName,
    string StoreName,
    string? Address,
    CustomerPayment Payment,
    string CustomerCode,
    string CustomerName,
    decimal PreviousBalance,
    decimal NewBalance,
    string CashierName,
    DateTimeOffset LocalTime,
    string? VoidNumber,
    DateTimeOffset? ReprintedAtLocal);

/// <summary>What a credit sale's receipt adds: the customer, the charged amount and the balance after the sale.</summary>
public sealed record CreditReceiptInfo(string CustomerCode, string CustomerName, decimal Charged, decimal BalanceAfter);

/// <summary>Payment slips and statements of account for the receipt printer, and the statement as CSV.</summary>
public static class CustomerDocuments
{
    public const string SlipTitle = "PAYMENT SLIP";

    public static ReceiptDocument PaymentSlip(PaymentSlipData data, PaperWidth width)
    {
        ArgumentNullException.ThrowIfNull(data);
        var p = data.Payment;
        var lines = Header(data.BusinessName, data.StoreName, data.Address);
        lines.Add(new ReceiptTextLine(SlipTitle, ReceiptAlignment.Center, Bold: true, DoubleSize: true));
        if (data.ReprintedAtLocal is { } reprint)
        {
            lines.Add(new ReceiptTextLine($"REPRINT {Time(reprint)}", ReceiptAlignment.Center, Bold: true));
        }

        if (data.VoidNumber is not null)
        {
            lines.Add(new ReceiptTextLine($"VOIDED ({data.VoidNumber})", ReceiptAlignment.Center, Bold: true));
        }

        lines.Add(new ReceiptColumnsLine("Payment", p.Number));
        lines.Add(new ReceiptColumnsLine("Date", Time(data.LocalTime)));
        lines.Add(new ReceiptColumnsLine("Received by", data.CashierName));
        lines.Add(new ReceiptColumnsLine("Customer", $"{data.CustomerName} ({data.CustomerCode})"));
        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine("Previous balance", Balance(data.PreviousBalance)));
        lines.Add(new ReceiptColumnsLine("AMOUNT PAID", Amount(p.Amount.Amount), Bold: true));
        lines.Add(new ReceiptColumnsLine(p.MethodName, Amount(p.Tendered.Amount)));
        if (!string.IsNullOrWhiteSpace(p.Reference))
        {
            lines.Add(new ReceiptTextLine($"  Ref {p.Reference}"));
        }

        if (p.Change.Amount > 0)
        {
            lines.Add(new ReceiptColumnsLine("CHANGE", Amount(p.Change.Amount), Bold: true));
        }

        lines.Add(new ReceiptColumnsLine(data.NewBalance < 0 ? "ADVANCE" : "NEW BALANCE", Amount(Math.Abs(data.NewBalance)), Bold: true));
        if (!string.IsNullOrWhiteSpace(p.Remarks))
        {
            lines.Add(new ReceiptTextLine(p.Remarks));
        }

        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptTextLine(ReceiptBuilder.UnregisteredHeader, ReceiptAlignment.Center));
        lines.Add(new ReceiptFeedLine(3));
        return new ReceiptDocument(width, lines);
    }

    public static ReceiptDocument Statement(CustomerStatement s, PaperWidth width)
    {
        ArgumentNullException.ThrowIfNull(s);
        var lines = Header(s.BusinessName, s.StoreName, null);
        lines.Add(new ReceiptTextLine("STATEMENT OF ACCOUNT", ReceiptAlignment.Center, Bold: true));
        lines.Add(new ReceiptColumnsLine("Customer", $"{s.CustomerName} ({s.CustomerCode})"));
        lines.Add(new ReceiptColumnsLine("Period", $"{Day(s.From)} to {Day(s.To)}"));
        if (s.Filter != StatementFilter.All)
        {
            lines.Add(new ReceiptTextLine(s.Filter == StatementFilter.ChargesOnly ? "Charges only" : "Payments only"));
        }

        lines.Add(new ReceiptColumnsLine("Printed", Time(s.PrintedAtLocal)));
        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine("Opening balance", Balance(s.OpeningBalance)));
        foreach (var l in s.Lines)
        {
            lines.Add(new ReceiptTextLine($"{l.OccurredAt.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)} {l.Description}"));
            var amount = l.Charge > 0 ? Amount(l.Charge) : "-" + Amount(l.Payment);
            lines.Add(new ReceiptColumnsLine($"  {l.Reference ?? string.Empty}", s.Filter == StatementFilter.All ? $"{amount}  {Balance(l.Balance)}" : amount));
        }

        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine("Total charges", Amount(s.TotalCharges)));
        lines.Add(new ReceiptColumnsLine("Total payments", Amount(s.TotalPayments)));
        lines.Add(new ReceiptColumnsLine(s.ClosingBalance < 0 ? "ADVANCE" : "BALANCE DUE", Amount(Math.Abs(s.ClosingBalance)), Bold: true));
        lines.Add(new ReceiptTextLine(ReceiptBuilder.UnregisteredHeader, ReceiptAlignment.Center));
        lines.Add(new ReceiptFeedLine(3));
        return new ReceiptDocument(width, lines);
    }

    public static string StatementCsv(CustomerStatement s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var sb = new StringBuilder();
        Csv.AppendRecord(sb, ["date", "description", "reference", "charge", "payment", "balance"]);
        Csv.AppendRecord(sb, [Day(s.From), "Opening balance", "", "", "", Plain(s.OpeningBalance)]);
        foreach (var l in s.Lines)
        {
            Csv.AppendRecord(sb, [l.OccurredAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), Csv.ProtectText(l.Description),
                Csv.ProtectText(l.Reference), l.Charge > 0 ? Plain(l.Charge) : "", l.Payment > 0 ? Plain(l.Payment) : "", Plain(l.Balance)]);
        }

        Csv.AppendRecord(sb, [Day(s.To), "Closing balance", "", Plain(s.TotalCharges), Plain(s.TotalPayments), Plain(s.ClosingBalance)]);
        return sb.ToString();
    }

    /// <summary>The lines a credit sale's receipt adds after the payments.</summary>
    internal static IEnumerable<ReceiptLine> CreditLines(CreditReceiptInfo info)
    {
        yield return new ReceiptSeparatorLine();
        yield return new ReceiptColumnsLine("Charged to account", Amount(info.Charged), Bold: true);
        yield return new ReceiptColumnsLine("Customer", $"{info.CustomerName} ({info.CustomerCode})");
        yield return new ReceiptColumnsLine(info.BalanceAfter < 0 ? "Advance after sale" : "Balance after sale", Amount(Math.Abs(info.BalanceAfter)),
            Bold: true);
        yield return new ReceiptFeedLine(1);
        yield return new ReceiptTextLine("Received the goods in good order:");
        yield return new ReceiptFeedLine(1);
        yield return new ReceiptTextLine("Signature ____________________");
    }

    private static List<ReceiptLine> Header(string business, string store, string? address)
    {
        var lines = new List<ReceiptLine>
        {
            new ReceiptTextLine(business, ReceiptAlignment.Center, Bold: true, DoubleSize: true),
            new ReceiptTextLine(store, ReceiptAlignment.Center),
        };
        if (!string.IsNullOrWhiteSpace(address))
        {
            lines.Add(new ReceiptTextLine(address, ReceiptAlignment.Center));
        }

        lines.Add(new ReceiptSeparatorLine('='));
        lines.Add(new ReceiptTextLine(ReceiptBuilder.UnregisteredHeader, ReceiptAlignment.Center, Bold: true));
        lines.Add(new ReceiptSeparatorLine('='));
        return lines;
    }

    private static string Time(DateTimeOffset t) => t.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Amount(decimal a) => a.ToString("#,##0.00", CultureInfo.InvariantCulture);

    private static string Plain(decimal a) => a.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Balance(decimal b) => b < 0 ? $"{Amount(-b)} adv" : Amount(b);
}

using UniversalPOS.Application.Abstractions.Hardware;

namespace UniversalPOS.Application.Sales;

/// <summary>An e-wallet, load or bills service slip as printed (not a sales document: the fee has its own).</summary>
public sealed record ServiceSlipData(DocumentHeader Header, string Number, string KindName, string ProviderName, string MaskedAccount,
    string? CustomerName, decimal Amount, decimal Fee, bool FeeDeducted, decimal Collect, decimal Give, string? Reference, string? FeeDocumentNumber,
    string UserName, DateTimeOffset LocalTime, bool Voided = false);

public static partial class ReceiptBuilder
{
    public const string ServiceSlipTitle = "SERVICE ACKNOWLEDGEMENT";

    public static ReceiptDocument BuildServiceSlip(ServiceSlipData data, PaperWidth width)
    {
        ArgumentNullException.ThrowIfNull(data);
        var lines = new List<ReceiptLine>();
        Header(lines, data.Header, ServiceSlipTitle);
        if (!data.Header.Registered)
        {
            lines.Add(new ReceiptTextLine(ServiceSlipTitle, ReceiptAlignment.Center, Bold: true));
        }

        if (data.Voided)
        {
            lines.Add(new ReceiptTextLine("*** VOIDED ***", ReceiptAlignment.Center, Bold: true, DoubleSize: true));
        }

        lines.Add(new ReceiptColumnsLine("Slip No.", data.Number, Bold: true));
        lines.Add(new ReceiptColumnsLine("Date", Time(data.LocalTime)));
        lines.Add(new ReceiptColumnsLine("Service", data.KindName));
        lines.Add(new ReceiptColumnsLine("Provider", data.ProviderName));
        if (!string.IsNullOrWhiteSpace(data.MaskedAccount))
        {
            lines.Add(new ReceiptColumnsLine("Number / account", data.MaskedAccount));
        }

        if (!string.IsNullOrWhiteSpace(data.CustomerName))
        {
            lines.Add(new ReceiptColumnsLine("Customer", data.CustomerName));
        }

        if (!string.IsNullOrWhiteSpace(data.Reference))
        {
            lines.Add(new ReceiptColumnsLine("Reference No.", data.Reference));
        }

        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine("Amount", Amount(data.Amount)));
        if (data.Fee != 0)
        {
            lines.Add(new ReceiptColumnsLine(data.FeeDeducted ? "Service fee (deducted)" : "Service fee", Amount(data.Fee)));
        }

        if (data.Collect != 0)
        {
            lines.Add(new ReceiptColumnsLine("TOTAL RECEIVED", Amount(data.Collect), Bold: true));
        }

        if (data.Give != 0)
        {
            lines.Add(new ReceiptColumnsLine("CASH GIVEN", Amount(data.Give), Bold: true));
        }

        if (data.FeeDocumentNumber is not null)
        {
            lines.Add(new ReceiptColumnsLine("Fee document", data.FeeDocumentNumber));
        }

        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine("Cashier", data.UserName));
        lines.Add(new ReceiptTextLine("Keep this slip for your records.", ReceiptAlignment.Center));
        lines.Add(new ReceiptTextLine("The amount is not a sale of the store.", ReceiptAlignment.Center));
        NoInputTax(lines);
        foreach (var s in SoftwareLines)
        {
            lines.Add(new ReceiptTextLine(s, ReceiptAlignment.Center));
        }

        lines.Add(new ReceiptFeedLine(3));
        return new ReceiptDocument(width, lines);
    }
}

using System.Globalization;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Gadgets;

namespace UniversalPOS.Application.Gadgets;

/// <summary>
/// The slips of Computers and gadgets and the lines it adds to a receipt. None of them is a sales document: the sale at the
/// till is the only one. No slip may say "No return, no exchange" (docs/COMPLIANCE-PH.md).
/// </summary>
public static class GadgetDocuments
{
    public const string DepositTitle = "DEPOSIT SLIP";
    public const string DepositBackTitle = "DEPOSIT GIVEN BACK";
    public const string QuotationTitle = "QUOTATION";
    public const string QuotationNote = "PRICE QUOTATION ONLY, NOT A SALE";
    public const string ClaimTitle = "WARRANTY CLAIM";
    public const string RepairTitle = "REPAIR JOB ORDER";
    public const string ServiceNote = "SERVICE SLIP, NOT A SALE";

    /// <summary>Serial numbers and warranty under an item on the receipt.</summary>
    internal static IEnumerable<ReceiptLine> UnitLines(IReadOnlyList<string> serials, WarrantyDates? warranty, DateOnly sold)
    {
        foreach (var s in serials)
        {
            yield return new ReceiptTextLine("  SN: " + GadgetSales.Split(s).Display);
        }

        if (warranty is not null)
        {
            yield return new ReceiptTextLine("  Warranty: " + warranty.Text(sold));
        }
    }

    internal static ReceiptDocument Deposit(StorePlace place, Reservation r, ReservationEntry entry, decimal tendered, string cashier, PaperWidth width,
        DateTimeOffset? reprintedAt = null, TerminalRegistration? registration = null)
    {
        var back = entry.Type == ReservationEntryType.Refund;
        // A registered counter prints the seller as registered with the BIR; the slip never says "not registered" there.
        var seller = registration is { IsComplete: true }
            ? place with { Business = registration.SellerName, Store = (registration.VatRegistered ? "VAT REG TIN " : "NON-VAT REG TIN ") + registration.Tin, Address = registration.SellerAddress }
            : place;
        var lines = Head(seller, back ? DepositBackTitle : DepositTitle, null, reprintedAt);
        lines.Add(new ReceiptColumnsLine("Slip", entry.Number ?? "-"));
        lines.Add(new ReceiptColumnsLine(r.IsPreOrder ? "Pre-order" : "Reservation", r.Number));
        lines.Add(new ReceiptColumnsLine("Date", Time(place.Local(entry.OccurredAt))));
        lines.Add(new ReceiptColumnsLine("Cashier", cashier));
        Customer(lines, r.CustomerName, r.Phone);
        lines.Add(new ReceiptSeparatorLine());
        Items(lines, r.Lines);
        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine("Total price", Money(r.Total)));

        // The balance as of this slip, so a reprint shows what the first print showed.
        var held = r.Entries.Where(e => e.OccurredAt <= entry.OccurredAt).Sum(e => e.Type switch
        {
            ReservationEntryType.Deposit or ReservationEntryType.PickUpVoided => e.Amount.Amount,
            ReservationEntryType.NewDate or ReservationEntryType.Cancelled => 0,
            _ => -e.Amount.Amount,
        });
        lines.Add(new ReceiptColumnsLine(back ? "GIVEN BACK" : "DEPOSIT", Money(entry.Amount.Amount), Bold: true));
        lines.Add(new ReceiptColumnsLine(entry.MethodName ?? "Cash", Money(tendered > 0 ? tendered : entry.Amount.Amount)));
        if (entry.Reference is not null)
        {
            lines.Add(new ReceiptTextLine($"  Ref {entry.Reference}"));
        }

        if (tendered > entry.Amount.Amount)
        {
            lines.Add(new ReceiptColumnsLine("CHANGE", Money(tendered - entry.Amount.Amount), Bold: true));
        }

        lines.Add(new ReceiptColumnsLine("Deposits so far", Money(held)));
        if (!back)
        {
            lines.Add(new ReceiptColumnsLine("TO PAY AT PICK-UP", Money(Math.Max(0, r.Total - held)), Bold: true));
            lines.Add(new ReceiptColumnsLine(r.IsPreOrder ? "Expected on" : "Pick up until", WarrantyDates.Day(r.Date)));
        }

        if (back && entry.Note is not null)
        {
            lines.Add(new ReceiptTextLine(entry.Note));
        }

        if (!back && r.Rule is not null)
        {
            lines.Add(new ReceiptSeparatorLine());
            lines.Add(new ReceiptTextLine(r.Rule));
        }

        lines.Add(new ReceiptFeedLine(1));
        lines.Add(new ReceiptTextLine("Customer ____________________"));
        lines.Add(new ReceiptSeparatorLine());
        ReceiptBuilder.NoInputTax(lines);
        if (registration is not { IsComplete: true })
        {
            lines.Add(new ReceiptTextLine(ReceiptBuilder.UnregisteredHeader, ReceiptAlignment.Center));
        }

        return End(lines, width);
    }

    internal static ReceiptDocument Quotation(StorePlace place, Quotation q, PaperWidth width)
    {
        var lines = Head(place, q.IsPackage ? "PACKAGE" : QuotationTitle, QuotationNote, null);
        lines.Add(new ReceiptColumnsLine("Number", q.Number));
        lines.Add(new ReceiptColumnsLine("Date", Time(place.Local(q.UpdatedAt))));
        lines.Add(new ReceiptTextLine(q.Title, Bold: true));
        if (q.CustomerName is not null)
        {
            Customer(lines, q.CustomerName, q.Phone);
        }

        if (q.PreparedBy is not null)
        {
            lines.Add(new ReceiptColumnsLine("Prepared by", q.PreparedBy));
        }

        lines.Add(new ReceiptSeparatorLine());
        Items(lines, q.Lines);
        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptColumnsLine("TOTAL", Money(q.Total), Bold: true));
        lines.Add(new ReceiptTextLine("Prices include VAT where it applies."));
        if (q.ValidUntil is { } until)
        {
            lines.Add(new ReceiptTextLine($"Prices hold until {WarrantyDates.Day(until)}, while stocks last.", Bold: true));
        }

        if (q.Notes is not null)
        {
            lines.Add(new ReceiptTextLine(q.Notes));
        }

        return End(lines, width);
    }

    /// <summary>The claim slip the customer keeps, and with <paramref name="release"/> the paper signed when the unit goes back.</summary>
    internal static ReceiptDocument Job(StorePlace place, JobOrder j, bool release, PaperWidth width)
    {
        var lines = Head(place, j.Kind == JobKind.Claim ? ClaimTitle : RepairTitle, release ? "RELEASED TO CUSTOMER" : ServiceNote, null);
        lines.Add(new ReceiptTextLine(j.Number, ReceiptAlignment.Center, Bold: true, DoubleSize: true));
        lines.Add(new ReceiptColumnsLine("Received", Time(place.Local(j.OpenedAt))));
        if (j.ReleasedAt is { } released && release)
        {
            lines.Add(new ReceiptColumnsLine("Released", Time(place.Local(released))));
        }

        Customer(lines, j.CustomerName, j.Phone);
        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptTextLine(j.ItemName, Bold: true));
        if (j.Serial is not null)
        {
            lines.Add(new ReceiptTextLine("  SN: " + GadgetSales.Split(j.Serial).Display));
        }

        lines.Add(new ReceiptTextLine("Problem: " + j.Problem));
        if (j.Accessories is not null)
        {
            lines.Add(new ReceiptTextLine("Came with: " + j.Accessories));
        }

        if (j.SaleNumber is not null)
        {
            lines.Add(new ReceiptColumnsLine("Bought on", j.SaleNumber + (j.SoldOn is { } sold ? ", " + WarrantyDates.Day(sold) : string.Empty)));
        }

        if (j.Warranty is { } warranty)
        {
            lines.Add(new ReceiptTextLine("Warranty: " + warranty.StateOn(DateOnly.FromDateTime(place.Local(j.OpenedAt).DateTime))));
        }

        if (j.IsReplaced && j.NewSerial is not null)
        {
            lines.Add(new ReceiptTextLine("Replaced with SN: " + GadgetSales.Split(j.NewSerial).Display, Bold: true));
            lines.Add(new ReceiptTextLine("The warranty dates stay the same."));
        }

        if (j.Lines.Count > 0)
        {
            lines.Add(new ReceiptSeparatorLine());
            Items(lines, j.Lines);
            lines.Add(new ReceiptColumnsLine(j.Total == 0 ? "FREE UNDER WARRANTY" : release ? "TOTAL" : "ESTIMATE", Money(j.Total), Bold: true));
            if (j.BillNumber is not null)
            {
                lines.Add(new ReceiptColumnsLine("Paid on", j.BillNumber));
            }
        }

        lines.Add(new ReceiptSeparatorLine());
        lines.Add(new ReceiptTextLine(release ? "I received my unit and everything that came with it." : "Bring this slip to get your unit back."));
        lines.Add(new ReceiptFeedLine(1));
        lines.Add(new ReceiptTextLine("Customer ____________________"));
        lines.Add(new ReceiptFeedLine(1));
        lines.Add(new ReceiptTextLine("Store    ____________________"));
        return End(lines, width);
    }

    private static List<ReceiptLine> Head(StorePlace place, string title, string? note, DateTimeOffset? reprintedAt)
    {
        var lines = new List<ReceiptLine>
        {
            new ReceiptTextLine(place.Business, ReceiptAlignment.Center, Bold: true, DoubleSize: true),
            new ReceiptTextLine(place.Store, ReceiptAlignment.Center),
        };
        if (!string.IsNullOrWhiteSpace(place.Address))
        {
            lines.Add(new ReceiptTextLine(place.Address, ReceiptAlignment.Center));
        }

        lines.Add(new ReceiptTextLine(title, ReceiptAlignment.Center, Bold: true, DoubleSize: true));
        if (note is not null)
        {
            lines.Add(new ReceiptTextLine(note, ReceiptAlignment.Center, Bold: true));
        }

        if (reprintedAt is { } at)
        {
            lines.Add(new ReceiptTextLine($"REPRINT {Time(place.Local(at))}", ReceiptAlignment.Center, Bold: true));
        }

        return lines;
    }

    private static void Customer(List<ReceiptLine> lines, string name, string? phone)
    {
        lines.Add(new ReceiptColumnsLine("Customer", name));
        if (phone is not null)
        {
            lines.Add(new ReceiptColumnsLine("Phone", phone));
        }
    }

    private static void Items(List<ReceiptLine> lines, IReadOnlyList<AgreedLine> items)
    {
        foreach (var l in items)
        {
            if (l.Slot is not null)
            {
                lines.Add(new ReceiptTextLine(l.Slot + ":"));
            }

            lines.Add(new ReceiptTextLine(l.Name));
            var quantity = $"  {l.Quantity.ToString("0.###", CultureInfo.InvariantCulture)} {l.UnitCode}";
            lines.Add(new ReceiptColumnsLine($"{quantity} x {Money(l.Price)}", Money(l.Amount)));
            foreach (var s in l.Serials ?? [])
            {
                lines.Add(new ReceiptTextLine("  SN: " + GadgetSales.Split(s).Display));
            }
        }
    }

    private static ReceiptDocument End(List<ReceiptLine> lines, PaperWidth width)
    {
        lines.Add(new ReceiptFeedLine(3));
        return new ReceiptDocument(width, lines);
    }

    private static string Money(decimal amount) => amount.ToString("#,##0.00", CultureInfo.InvariantCulture);

    private static string Time(DateTimeOffset local) => local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}

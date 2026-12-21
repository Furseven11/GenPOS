using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Cash;

/// <summary>Builds the totals of X- and Z-readings from shift movements, sales and the terminal totals ledger.</summary>
internal static class ReadingCalculator
{
    private static readonly HashSet<CashMovementKind> DrawerOnly = [CashMovementKind.CashIn, CashMovementKind.CashOut, CashMovementKind.NoSale,
        CashMovementKind.ServiceIn, CashMovementKind.ServiceOut];

    public static IReadOnlyList<MethodTotal> Methods(IEnumerable<CashMovement> movements) =>
        movements.Where(m => !DrawerOnly.Contains(m.Kind))
            .GroupBy(m => m.MethodCode)
            .Select(g => new MethodTotal(g.Key, g.First().MethodName, g.First().IsCash,
                g.Where(m => m.Kind == CashMovementKind.Sale).Sum(m => m.Amount.Amount),
                -g.Where(m => m.Kind is CashMovementKind.SaleVoid or CashMovementKind.Return).Sum(m => m.Amount.Amount),
                g.Where(m => m.Kind is CashMovementKind.Payment or CashMovementKind.PaymentVoid).Sum(m => m.Amount.Amount)))
            .OrderByDescending(m => m.IsCash).ThenBy(m => m.Name, StringComparer.Ordinal)
            .ToList();

    public static IReadOnlyList<CashMoveLine> CashMoves(IEnumerable<CashMovement> movements) =>
        movements.Where(m => m.Kind is CashMovementKind.CashIn or CashMovementKind.CashOut)
            .Select(m => new CashMoveLine(m.DocumentNumber, m.Kind == CashMovementKind.CashIn ? "Cash in" : "Cash out", ReasonText(m.Reason), m.Amount.Amount,
                m.Note))
            .ToList();

    /// <summary>Customers' money taken in for e-wallet, load and bills services (not sales; Sprint 08d).</summary>
    public static decimal ServicesIn(IEnumerable<CashMovement> movements) =>
        movements.Where(m => m.Kind == CashMovementKind.ServiceIn).Sum(m => m.Amount.Amount);

    /// <summary>Cash given out for e-wallet cash-outs and service voids, as a positive amount.</summary>
    public static decimal ServicesOut(IEnumerable<CashMovement> movements) =>
        -movements.Where(m => m.Kind == CashMovementKind.ServiceOut).Sum(m => m.Amount.Amount);

    public static string ReasonText(CashReason? reason) => reason switch
    {
        CashReason.ChangeFund => "Change fund",
        CashReason.Pickup => "Pickup to safe",
        CashReason.Expense => "Expense",
        CashReason.Other => "Other",
        CashReason.SupplierPayment => "Supplier payment",
        CashReason.ServiceFloat => "Service wallet",
        CashReason.Tip => "Tip",
        _ => "No sale",
    };

    /// <summary>Order-type, delivery channel and service charge lines (Sprint 08e Step 4) from the period's sales, voided ones left out.</summary>
    public static ReadingTotals WithFood(ReadingTotals totals, IReadOnlyList<Sale> sales)
    {
        var food = sales.Where(s => s.OrderType != OrderType.None && s.Status == SaleStatus.Completed).ToList();
        if (food.Count == 0)
        {
            return totals;
        }

        return totals with
        {
            OrderTypes = food.GroupBy(s => s.OrderType).OrderBy(g => g.Key)
                .Select(g => new OrderTypeTotal(TypeName(g.Key), g.Count(), g.Sum(s => s.Total.Amount))).ToList(),
            ServiceCharge = food.Sum(s => s.ServiceChargeTotal.Amount),
            Channels = food.Where(s => s.ChannelId is not null).GroupBy(s => s.ChannelId)
                .Select(g => new ChannelTotal(g.OrderByDescending(s => s.OccurredAt).First().ChannelName!, g.Count(), g.Sum(s => s.Total.Amount),
                    g.Sum(s => s.ChannelCommission.Amount)))
                .OrderBy(c => c.Name, StringComparer.Ordinal).ToList(),
            Guests = food.Sum(s => s.GuestCount),
        };
    }

    private static string TypeName(OrderType type) => type switch
    {
        OrderType.DineIn => "Dine-in",
        OrderType.TakeOut => "Take-out",
        _ => "Delivery",
    };

    /// <summary>Totals of a shift from its own sales and movements.</summary>
    public static ReadingTotals Shift(CashSession shift, IReadOnlyList<CashMovement> movements, IReadOnlyList<Sale> sales,
        IReadOnlyDictionary<Guid, string> names, string number, DateOnly businessDate, DateTimeOffset fromLocal, DateTimeOffset toLocal,
        string preparedBy, string? approvedBy, bool soFar) =>
        WithFood(ShiftOnly(shift, movements, sales, names, number, businessDate, fromLocal, toLocal, preparedBy, approvedBy, soFar), sales);

    private static ReadingTotals ShiftOnly(CashSession shift, IReadOnlyList<CashMovement> movements, IReadOnlyList<Sale> sales,
        IReadOnlyDictionary<Guid, string> names, string number, DateOnly businessDate, DateTimeOffset fromLocal, DateTimeOffset toLocal,
        string preparedBy, string? approvedBy, bool soFar)
    {
        var ordered = sales.OrderBy(s => s.OccurredAt).ThenBy(s => s.InvoiceNumber, StringComparer.Ordinal).ToList();
        var voids = movements.Where(m => m.Kind == CashMovementKind.SaleVoid).GroupBy(m => m.DocumentId).ToList();
        var returns = movements.Where(m => m.Kind == CashMovementKind.Return).GroupBy(m => m.DocumentId).ToList();
        var voidNumbers = voids.Select(g => g.First().DocumentNumber).Order(StringComparer.Ordinal).ToList();
        var returnNumbers = returns.Select(g => g.First().DocumentNumber).Order(StringComparer.Ordinal).ToList();
        var expected = CashSession.Expected(shift.StartingFund, movements).Amount;
        return new ReadingTotals(
            ReadingType.X, number, null, shift.Number, businessDate, fromLocal, toLocal,
            ordered.Sum(s => s.GrossTotal.Amount),
            ordered.Sum(s => (s.LineDiscounts + s.SaleDiscount).Amount),
            ordered.Sum(s => s.SpecialDiscounts.Amount),
            ordered.Sum(s => s.VatExemptions.Amount),
            ordered.Sum(s => s.Total.Amount),
            ordered.Sum(s => s.VatableSales.Amount),
            ordered.Sum(s => s.VatAmount.Amount),
            ordered.Sum(s => s.VatExemptSales.Amount),
            ordered.Sum(s => s.ZeroRatedSales.Amount),
            -voids.Sum(g => g.Sum(m => m.Amount.Amount)),
            -returns.Sum(g => g.Sum(m => m.Amount.Amount)),
            ordered.Count, voids.Count, returns.Count,
            ordered.FirstOrDefault()?.InvoiceNumber, ordered.LastOrDefault()?.InvoiceNumber,
            voidNumbers.FirstOrDefault(), voidNumbers.LastOrDefault(), returnNumbers.FirstOrDefault(), returnNumbers.LastOrDefault(),
            null, null,
            Methods(movements),
            movements.Where(m => m.Kind == CashMovementKind.CashIn).Sum(m => m.Amount.Amount),
            -movements.Where(m => m.Kind == CashMovementKind.CashOut).Sum(m => m.Amount.Amount),
            movements.Count(m => m.Kind == CashMovementKind.NoSale),
            CashMoves(movements),
            shift.StartingFund.Amount,
            expected,
            shift.IsOpen ? null : shift.CountedCash.Amount,
            shift.IsOpen ? null : shift.OverShort.Amount,
            shift.IsOpen ? null : shift.OverShortReason,
            ordered.GroupBy(s => s.UserId)
                .Select(g => new CashierTotal(names.GetValueOrDefault(g.Key, "?"), g.Count(), g.Sum(s => s.Total.Amount)))
                .OrderBy(c => c.Name, StringComparer.Ordinal).ToList(),
            [],
            preparedBy, approvedBy, soFar,
            ServicesIn(movements), ServicesOut(movements));
    }

    /// <summary>Totals of a Z-reading: the terminal totals entries since the previous Z plus the shifts it closes off.</summary>
    public static ReadingTotals Day(IReadOnlyList<TerminalTotalEntry> entries, IReadOnlyList<CashSession> shifts, IReadOnlyList<CashMovement> movements,
        IReadOnlyDictionary<Guid, string> names, string number, long zCounter, DateOnly businessDate, DateTimeOffset fromLocal, DateTimeOffset toLocal,
        decimal previousGrandTotal, string preparedBy, string? approvedBy, IReadOnlyList<Sale>? sales = null) =>
        WithFood(DayOnly(entries, shifts, movements, names, number, zCounter, businessDate, fromLocal, toLocal, previousGrandTotal, preparedBy, approvedBy),
            sales ?? []);

    private static ReadingTotals DayOnly(IReadOnlyList<TerminalTotalEntry> entries, IReadOnlyList<CashSession> shifts, IReadOnlyList<CashMovement> movements,
        IReadOnlyDictionary<Guid, string> names, string number, long zCounter, DateOnly businessDate, DateTimeOffset fromLocal, DateTimeOffset toLocal,
        decimal previousGrandTotal, string preparedBy, string? approvedBy)
    {
        static (string? First, string? Last) Range(IEnumerable<TerminalTotalEntry> list, string type)
        {
            var of = list.Where(e => e.DocumentType == type).OrderBy(e => e.Sequence).ToList();
            return (of.FirstOrDefault()?.DocumentNumber, of.LastOrDefault()?.DocumentNumber);
        }

        var net = entries.Sum(e => e.NetSales.Amount);
        var sale = Range(entries, "SALE");
        var voids = Range(entries, "VOID");
        var returns = Range(entries, "RETURN");
        var salesByUser = movements.Where(m => m.Kind == CashMovementKind.Sale).GroupBy(m => m.UserId);
        return new ReadingTotals(
            ReadingType.Z, number, zCounter, null, businessDate, fromLocal, toLocal,
            entries.Sum(e => e.GrossSales.Amount),
            entries.Sum(e => e.RegularDiscounts.Amount),
            entries.Sum(e => e.SpecialDiscounts.Amount),
            entries.Sum(e => e.VatExemptions.Amount),
            net,
            entries.Sum(e => e.VatableSales.Amount),
            entries.Sum(e => e.Vat.Amount),
            entries.Sum(e => e.VatExemptSales.Amount),
            entries.Sum(e => e.ZeroRatedSales.Amount),
            entries.Sum(e => e.Voids.Amount),
            entries.Sum(e => e.Returns.Amount),
            entries.Sum(e => e.Invoices), entries.Sum(e => e.VoidCount), entries.Sum(e => e.ReturnCount),
            sale.First, sale.Last, voids.First, voids.Last, returns.First, returns.Last,
            previousGrandTotal, previousGrandTotal + net,
            Methods(movements),
            movements.Where(m => m.Kind == CashMovementKind.CashIn).Sum(m => m.Amount.Amount),
            -movements.Where(m => m.Kind == CashMovementKind.CashOut).Sum(m => m.Amount.Amount),
            movements.Count(m => m.Kind == CashMovementKind.NoSale),
            [],
            shifts.Sum(s => s.StartingFund.Amount),
            shifts.Count == 0 ? null : shifts.Sum(s => s.ExpectedCash.Amount),
            shifts.Count == 0 ? null : shifts.Sum(s => s.CountedCash.Amount),
            shifts.Count == 0 ? null : shifts.Sum(s => s.OverShort.Amount),
            null,
            salesByUser.Select(g => new CashierTotal(names.GetValueOrDefault(g.Key, "?"), g.Select(m => m.DocumentId).Distinct().Count(),
                    g.Sum(m => m.Amount.Amount)))
                .OrderBy(c => c.Name, StringComparer.Ordinal).ToList(),
            shifts.Select(s => new ShiftLine(s.Number, names.GetValueOrDefault(s.OpenedBy, "?"), s.ExpectedCash.Amount, s.CountedCash.Amount,
                s.OverShort.Amount)).ToList(),
            preparedBy, approvedBy, false,
            ServicesIn(movements), ServicesOut(movements));
    }
}

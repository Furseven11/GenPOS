using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Domain.Cash;

namespace UniversalPOS.Application.Cash;

/// <summary>A cash in, cash out or no-sale in the shift.</summary>
public sealed record ShiftMovementRow(DateTimeOffset LocalTime, string Number, string Kind, string Reason, decimal Amount, string? Note, string UserName);

/// <param name="Expected">Expected cash in the drawer now (the screen hides it during a blind count).</param>
public sealed record ShiftView(Guid Id, long Number, string OpenedByName, DateTimeOffset OpenedAtLocal, decimal StartingFund, decimal Expected,
    int SalesCount, decimal Sales, IReadOnlyList<ShiftMovementRow> CashMoves, bool OpenedByMe);

/// <param name="MissedZ">Reminder when an earlier business day has no Z-reading yet.</param>
public sealed record ShiftStatus(ShiftView? Open, CashSettings Settings, string? MissedZ);

public sealed record OpenShiftCommand(decimal StartingFund, Guid? ApprovalId = null);

/// <param name="In">True = cash in, false = cash out.</param>
public sealed record CashMoveCommand(bool In, CashReason Reason, decimal Amount, string? Note, Guid? ApprovalId = null);

public sealed record NoSaleCommand(string Reason, Guid? ApprovalId = null);

/// <summary>The counted cash: bills and coins, or one total when <see cref="Lines"/> is empty.</summary>
public sealed record CountInput(IReadOnlyList<CashCountLine>? Lines, decimal? Total)
{
    public decimal Counted => Lines is { Count: > 0 } lines ? lines.Sum(l => l.Amount) : Total ?? 0m;
}

public sealed record ClosePreview(decimal Expected, decimal Counted, decimal OverShort, bool NeedsReason, bool NeedsManager);

public sealed record CloseShiftCommand(CountInput Count, string? Reason, Guid? ApprovalId = null);

public sealed record CloseShiftResult(Guid ReadingId, long ShiftNumber, decimal Expected, decimal Counted, decimal OverShort, ReceiptDocument XReading);

public sealed record CashSlipResult(string Number, ReceiptDocument Slip);

/// <param name="Blocked">Why no Z-reading can be taken now, else null.</param>
/// <param name="Day">The business day the next Z-reading covers.</param>
/// <param name="ClosesToday">Taking it closes today: this counter can't sell again until the next day.</param>
public sealed record ZCheck(bool CanTake, string? Blocked, int Documents, long NextZCounter, DateOnly? Day = null, bool ClosesToday = false);

public sealed record ZResult(Guid ReadingId, string Number, long ZCounter, decimal NetSales, decimal PresentGrandTotal, ReceiptDocument Document);

public sealed record ReadingRow(Guid Id, ReadingType Type, string Number, DateOnly BusinessDate, DateTimeOffset CreatedAtLocal, decimal NetSales,
    decimal GrossSales, string Detail);

public sealed record SaveCashSettingsCommand(CashSettings Settings, Guid? ApprovalId = null);

/// <summary>Sales, refunds and collections of one payment method in a reading.</summary>
public sealed record MethodTotal(string Code, string Name, bool IsCash, decimal Sales, decimal Refunds, decimal Collections);

public sealed record CashierTotal(string Name, int Sales, decimal Net);

public sealed record CashMoveLine(string Number, string Kind, string Reason, decimal Amount, string? Note);

public sealed record ShiftLine(long Number, string OpenedBy, decimal Expected, decimal Counted, decimal OverShort);

/// <summary>Everything an X- or Z-reading prints; stored as JSON with the reading so a reprint is identical.</summary>
public sealed record ReadingTotals(
    ReadingType Type,
    string Number,
    long? ZCounter,
    long? ShiftNumber,
    DateOnly BusinessDate,
    DateTimeOffset FromLocal,
    DateTimeOffset ToLocal,
    decimal Gross,
    decimal RegularDiscounts,
    decimal SpecialDiscounts,
    decimal VatExemptions,
    decimal Net,
    decimal VatableSales,
    decimal Vat,
    decimal VatExemptSales,
    decimal ZeroRatedSales,
    decimal Voids,
    decimal Returns,
    int SalesCount,
    int VoidCount,
    int ReturnCount,
    string? FirstSale,
    string? LastSale,
    string? FirstVoid,
    string? LastVoid,
    string? FirstReturn,
    string? LastReturn,
    decimal? PreviousGrandTotal,
    decimal? PresentGrandTotal,
    IReadOnlyList<MethodTotal> Methods,
    decimal CashIn,
    decimal CashOut,
    int NoSaleCount,
    IReadOnlyList<CashMoveLine> CashMoves,
    decimal StartingFund,
    decimal? Expected,
    decimal? Counted,
    decimal? OverShort,
    string? OverShortReason,
    IReadOnlyList<CashierTotal> Cashiers,
    IReadOnlyList<ShiftLine> Shifts,
    string PreparedBy,
    string? ApprovedBy,
    bool SoFar = false,
    decimal ServicesIn = 0,
    decimal ServicesOut = 0,
    IReadOnlyList<OrderTypeTotal>? OrderTypes = null,
    decimal ServiceCharge = 0,
    IReadOnlyList<ChannelTotal>? Channels = null,
    int Guests = 0,
    ReadingBreakdown? Bir = null);

/// <summary>Sales split by tax, VAT-inclusive total = Vatable + Vat + Exempt + ZeroRated.</summary>
public sealed record TaxSplit(decimal Vatable, decimal Vat, decimal Exempt, decimal ZeroRated)
{
    public static TaxSplit Zero { get; } = new(0, 0, 0, 0);

    public TaxSplit Plus(TaxSplit o) => new(Vatable + o.Vatable, Vat + o.Vat, Exempt + o.Exempt, ZeroRated + o.ZeroRated);
}

/// <summary>One special-discount type on a reading: discounts given and the VAT taken off.</summary>
public sealed record SpecialTotal(string Code, string Name, int Count, decimal Discount, decimal VatExemption);

/// <summary>
/// The parts of a reading the BIR asks for since version 0.50.0 (null on older readings): special discounts per type, and
/// the taxes of the voids and returns, so net sales can be shown after them.
/// </summary>
public sealed record ReadingBreakdown(IReadOnlyList<SpecialTotal> Specials, TaxSplit Voids, TaxSplit Returns);

/// <summary>Food sales of one order type on a reading (Sprint 08e Step 4); voided sales are left out.</summary>
public sealed record OrderTypeTotal(string Name, int Count, decimal Amount);

/// <summary>Delivery sales of one channel on a reading, with the channel's commission.</summary>
public sealed record ChannelTotal(string Name, int Count, decimal Amount, decimal Commission);

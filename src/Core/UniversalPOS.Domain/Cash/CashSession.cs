using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Cash;

public enum CashSessionStatus
{
    Open = 1,
    Closed = 2,
}

/// <summary>One counted bill or coin at the close of a shift.</summary>
public sealed record CashCountLine(decimal Denomination, int Quantity)
{
    public decimal Amount => Denomination * Quantity;
}

/// <summary>
/// A shift on one terminal (one cash drawer): opened with a starting fund, every drawer effect is a
/// <see cref="CashMovement"/>, closed with a cash count. Expected cash = starting fund + the cash amounts of its
/// movements. Once closed, only the Z-reading that covers it is recorded on it.
/// </summary>
public sealed class CashSession : Entity, ITenantOwned
{
    private readonly List<CashSessionCount> _counts = [];

    public CashSession(Guid id, Guid tenantId, Guid branchId, Guid deviceId, long number, Guid openedBy, Money startingFund, DateTimeOffset openedAt)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        if (number <= 0)
        {
            throw new DomainException("The shift number must be positive.");
        }

        if (startingFund.IsNegative || startingFund.Amount != decimal.Round(startingFund.Amount, 2))
        {
            throw new DomainException("Enter the starting cash in pesos and centavos (zero or more).");
        }

        Number = number;
        OpenedBy = Guard.NotEmpty(openedBy, nameof(openedBy));
        StartingFund = startingFund;
        OpenedAt = Guard.Utc(openedAt, nameof(openedAt));
        Status = CashSessionStatus.Open;
    }

    private CashSession() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    /// <summary>Shift number on this terminal (1, 2, 3 ...).</summary>
    public long Number { get; private set; }

    public Guid OpenedBy { get; private set; }

    public DateTimeOffset OpenedAt { get; private set; }

    public Money StartingFund { get; private set; }

    public CashSessionStatus Status { get; private set; }

    public Guid? ClosedBy { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    public Money ExpectedCash { get; private set; }

    public Money CountedCash { get; private set; }

    /// <summary>Counted minus expected: positive = over, negative = short.</summary>
    public Money OverShort { get; private set; }

    public string? OverShortReason { get; private set; }

    public Guid? ApprovedBy { get; private set; }

    /// <summary>The Z-reading that covers this shift (set once, when the Z is taken).</summary>
    public Guid? ZReadingId { get; private set; }

    public long RowVersion { get; private set; } = 1;

    public IReadOnlyList<CashSessionCount> Counts => _counts;

    public bool IsOpen => Status == CashSessionStatus.Open;

    /// <summary>Expected cash in the drawer: the starting fund plus the cash amounts of the shift's movements.</summary>
    public static Money Expected(Money startingFund, IEnumerable<CashMovement> movements)
    {
        ArgumentNullException.ThrowIfNull(movements);
        return startingFund + new Money(movements.Where(m => m.IsCash).Sum(m => m.Amount.Amount));
    }

    /// <summary>Over (+) or short (−) for a count.</summary>
    public static Money Variance(Money expected, Money counted) => counted - expected;

    /// <summary>Closes the shift. Any over/short needs a reason; the approval over the limit is checked by the caller.</summary>
    public void Close(Money expected, Money counted, IReadOnlyList<CashCountLine>? lines, string? reason, Guid closedBy, Guid? approvedBy,
        DateTimeOffset now)
    {
        if (!IsOpen)
        {
            throw new DomainException("This shift is already closed.");
        }

        if (counted.IsNegative || counted.Amount != decimal.Round(counted.Amount, 2))
        {
            throw new DomainException("Enter the counted cash in pesos and centavos.");
        }

        if (lines is { Count: > 0 })
        {
            if (lines.Any(l => l.Quantity < 0 || l.Denomination <= 0))
            {
                throw new DomainException("Counts can't be negative.");
            }

            if (lines.Sum(l => l.Amount) != counted.Amount)
            {
                throw new DomainException("The counted total doesn't match the bills and coins entered.");
            }

            if (lines.Select(l => l.Denomination).Distinct().Count() != lines.Count)
            {
                throw new DomainException("Each bill or coin may appear once in the count.");
            }
        }

        var variance = Variance(expected, counted);
        var why = Guard.Optional(reason, "Reason", 200);
        if (variance != Money.Zero && why is null)
        {
            throw new DomainException(variance.IsNegative ? "The drawer is short: enter the reason." : "The drawer is over: enter the reason.");
        }

        if (now < OpenedAt)
        {
            throw new DomainException("A shift can't close before it opened.");
        }

        ExpectedCash = expected;
        CountedCash = counted;
        OverShort = variance;
        OverShortReason = why;
        ClosedBy = Guard.NotEmpty(closedBy, nameof(closedBy));
        ApprovedBy = approvedBy;
        ClosedAt = Guard.Utc(now, nameof(now));
        Status = CashSessionStatus.Closed;
        foreach (var l in lines ?? [])
        {
            if (l.Quantity > 0)
            {
                _counts.Add(new CashSessionCount(l.Denomination, l.Quantity));
            }
        }

        RowVersion++;
    }

    public void MarkInZ(Guid readingId)
    {
        if (IsOpen)
        {
            throw new DomainException("Close the shift before the Z-reading.");
        }

        if (ZReadingId is not null)
        {
            throw new DomainException("This shift is already in a Z-reading.");
        }

        ZReadingId = Guard.NotEmpty(readingId, nameof(readingId));
        RowVersion++;
    }
}

/// <summary>A bill or coin counted at close (owned by the session).</summary>
public sealed class CashSessionCount
{
    internal CashSessionCount(decimal denomination, int quantity)
    {
        Denomination = denomination;
        Quantity = quantity;
        Amount = new Money(denomination * quantity);
    }

    private CashSessionCount() { }

    public decimal Denomination { get; private set; }

    public int Quantity { get; private set; }

    public Money Amount { get; private set; }
}

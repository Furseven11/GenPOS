using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Cash;

public enum ReadingType
{
    /// <summary>Shift (cashier accountability) reading.</summary>
    X = 1,

    /// <summary>End-of-day terminal reading with the Z-counter.</summary>
    Z = 2,
}

/// <summary>
/// A stored X- or Z-reading: the key totals as columns, the full breakdown as JSON and the printed text. Immutable.
/// A Z-reading covers the terminal totals entries after the previous Z (<see cref="FromSequence"/> to
/// <see cref="ToSequence"/>), so present grand total = previous grand total + net sales of the period.
/// </summary>
public sealed class Reading : Entity, ITenantOwned
{
    public Reading(Guid id, Guid tenantId, Guid branchId, Guid deviceId, ReadingType type, string number, long? zCounter, Guid? sessionId,
        DateOnly businessDate, DateTimeOffset periodFrom, DateTimeOffset periodTo, long fromSequence, long toSequence,
        Money previousGrandTotal, Money presentGrandTotal, Money grossSales, Money netSales, string totalsJson, string text, Guid createdBy,
        Guid? approvedBy, DateTimeOffset createdAt)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        Number = Guard.Required(number, "Reading number", 40);
        if (type == ReadingType.Z)
        {
            if (zCounter is not > 0)
            {
                throw new DomainException("A Z-reading needs its Z-counter.");
            }

            if (presentGrandTotal != previousGrandTotal + netSales)
            {
                throw new DomainException("The grand totals don't add up to the net sales of the period.");
            }

            if (toSequence < fromSequence - 1)
            {
                throw new DomainException("The Z-reading period is not valid.");
            }
        }
        else if (sessionId is null)
        {
            throw new DomainException("An X-reading belongs to a shift.");
        }

        if (periodTo < periodFrom)
        {
            throw new DomainException("The reading period ends before it starts.");
        }

        Type = type;
        ZCounter = zCounter;
        SessionId = sessionId;
        BusinessDate = businessDate;
        PeriodFrom = Guard.Utc(periodFrom, nameof(periodFrom));
        PeriodTo = Guard.Utc(periodTo, nameof(periodTo));
        FromSequence = fromSequence;
        ToSequence = toSequence;
        PreviousGrandTotal = previousGrandTotal;
        PresentGrandTotal = presentGrandTotal;
        GrossSales = grossSales;
        NetSales = netSales;
        TotalsJson = string.IsNullOrWhiteSpace(totalsJson) ? throw new DomainException("The reading has no totals.") : totalsJson;
        Text = string.IsNullOrWhiteSpace(text) ? throw new DomainException("The reading has no text.") : text;
        CreatedBy = Guard.NotEmpty(createdBy, nameof(createdBy));
        ApprovedBy = approvedBy;
        CreatedAt = Guard.Utc(createdAt, nameof(createdAt));
    }

    private Reading() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public ReadingType Type { get; private set; }

    public string Number { get; private set; } = null!;

    public long? ZCounter { get; private set; }

    public Guid? SessionId { get; private set; }

    public DateOnly BusinessDate { get; private set; }

    public DateTimeOffset PeriodFrom { get; private set; }

    public DateTimeOffset PeriodTo { get; private set; }

    public long FromSequence { get; private set; }

    public long ToSequence { get; private set; }

    public Money PreviousGrandTotal { get; private set; }

    public Money PresentGrandTotal { get; private set; }

    public Money GrossSales { get; private set; }

    public Money NetSales { get; private set; }

    public string TotalsJson { get; private set; } = null!;

    public string Text { get; private set; } = null!;

    public Guid CreatedBy { get; private set; }

    public Guid? ApprovedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
}

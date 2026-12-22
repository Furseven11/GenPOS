using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Gadgets;

public enum ReservationStatus
{
    Open = 1,
    PickedUp = 2,
    Cancelled = 3,
}

public enum ReservationEntryType
{
    Deposit = 1,

    /// <summary>Money given back.</summary>
    Refund = 2,

    /// <summary>Money the store keeps under its own cancellation rule.</summary>
    Kept = 3,

    /// <summary>The sale at pick-up, which used the deposit.</summary>
    PickedUp = 4,

    /// <summary>That sale was voided: the deposit is the customer's again.</summary>
    PickUpVoided = 5,
    Cancelled = 6,
    NewDate = 7,
}

public sealed class ReservationEntry
{
    public ReservationEntry(Guid id, ReservationEntryType type, Guid deviceId, Guid userId, string? userName, DateTimeOffset occurredAt, Money amount,
        string? methodCode = null, string? methodName = null, string? reference = null, string? number = null, string? note = null,
        Guid? saleId = null, Guid? approvedBy = null, DateOnly? date = null)
    {
        Id = Guard.NotEmpty(id, nameof(id));
        Type = Enum.IsDefined(type) ? type : throw new DomainException("Unknown reservation record.");
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        UserId = Guard.NotEmpty(userId, nameof(userId));
        UserName = Guard.Optional(userName, "User", 100);
        OccurredAt = Guard.Utc(occurredAt, nameof(occurredAt));
        var money = type is ReservationEntryType.Deposit or ReservationEntryType.Refund or ReservationEntryType.Kept;
        if (money ? amount <= Money.Zero : amount.IsNegative)
        {
            throw new DomainException("Enter an amount more than zero.");
        }

        if (amount.Amount != decimal.Round(amount.Amount, 2))
        {
            throw new DomainException("Enter the amount in pesos and centavos.");
        }

        Amount = amount;
        MethodCode = Guard.Optional(methodCode, "Payment method", 20);
        MethodName = Guard.Optional(methodName, "Payment method", 50);
        Reference = Guard.Optional(reference, "Reference", 60);
        Number = Guard.Optional(number, "Number", 40);
        Note = Guard.Optional(note, "Note", 300);
        SaleId = saleId;
        ApprovedBy = approvedBy;
        Date = date;
    }

    private ReservationEntry() { }

    public Guid Id { get; private set; }

    public ReservationEntryType Type { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid UserId { get; private set; }

    public string? UserName { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public Money Amount { get; private set; }

    public string? MethodCode { get; private set; }

    public string? MethodName { get; private set; }

    public string? Reference { get; private set; }

    /// <summary>Slip number of a deposit or refund, or the sale number at pick-up.</summary>
    public string? Number { get; private set; }

    public string? Note { get; private set; }

    public Guid? SaleId { get; private set; }

    public Guid? ApprovedBy { get; private set; }

    public DateOnly? Date { get; private set; }
}

/// <summary>
/// Items kept for a customer, or ordered for them, against a deposit (docs/SPRINT-14.md §4). The deposit is the customer's
/// money until the sale at pick-up uses it; it is never a sale by itself.
/// </summary>
public sealed class Reservation : Entity, ITenantOwned
{
    private readonly List<ReservationEntry> _entries = [];

    public Reservation(Guid id, Guid tenantId, Guid branchId, Guid deviceId, string number, bool isPreOrder, Guid? customerId, string customerName,
        string? phone, IEnumerable<AgreedLine> lines, DateOnly date, string? rule, string? notes, DateTimeOffset createdAt)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        Number = Guard.Required(number, "Number", 40);
        IsPreOrder = isPreOrder;
        CustomerId = customerId == Guid.Empty ? null : customerId;
        CustomerName = Guard.Required(customerName, "Customer name", 100);
        Phone = Guard.Optional(phone, "Phone", 30);
        Lines = AgreedLine.Check(lines, required: true);
        FirstDate = Date = date;
        Rule = Guard.Optional(rule, "Cancellation rule", 500);
        Notes = Guard.Optional(notes, "Notes", 300);
        CreatedAt = Guard.Utc(createdAt, nameof(createdAt));
        UpdatedAt = CreatedAt;
        Status = ReservationStatus.Open;
    }

    private Reservation() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public string Number { get; private set; } = null!;

    /// <summary>Not in stock yet: ordered for the customer.</summary>
    public bool IsPreOrder { get; private set; }

    public Guid? CustomerId { get; private set; }

    public string CustomerName { get; private set; } = null!;

    public string? Phone { get; private set; }

    public IReadOnlyList<AgreedLine> Lines { get; private set; } = [];

    /// <summary>Pick up on or before this day; for a pre-order, when it should arrive.</summary>
    public DateOnly Date { get; private set; }

    public DateOnly FirstDate { get; private set; }

    /// <summary>The store's own rule about cancelled deposits, as printed on the slip that day.</summary>
    public string? Rule { get; private set; }

    public string? Notes { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public ReservationStatus Status { get; private set; }

    /// <summary>The customer's money the store holds now.</summary>
    public Money Balance { get; private set; }

    /// <summary>Kept by the store when cancelled.</summary>
    public Money Kept { get; private set; }

    public Guid? SaleId { get; private set; }

    public string? SaleNumber { get; private set; }

    public long RowVersion { get; private set; } = 1;

    public IReadOnlyList<ReservationEntry> Entries => _entries;

    public decimal Total => AgreedLine.Total(Lines);

    public decimal ToPay => Math.Max(0, Total - Balance.Amount);

    /// <summary>These units can't be sold to anyone else. A pre-order holds nothing until it arrives.</summary>
    public bool HoldsStock => Status == ReservationStatus.Open && !IsPreOrder;

    public void CheckOpen()
    {
        if (Status != ReservationStatus.Open)
        {
            throw new DomainException(Status == ReservationStatus.PickedUp ? "This reservation was picked up." : "This reservation is cancelled.");
        }
    }

    public void CheckDeposit(decimal amount)
    {
        CheckOpen();
        if (amount > ToPay)
        {
            throw new DomainException($"Only ₱{ToPay:#,##0.00} is left to pay.");
        }
    }

    public bool Apply(ReservationEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_entries.Any(e => e.Id == entry.Id))
        {
            return false;
        }

        _entries.Add(entry);
        Recompute();
        RowVersion++;
        return true;
    }

    private void Recompute()
    {
        decimal held = 0, kept = 0;
        Status = ReservationStatus.Open;
        Date = FirstDate;
        SaleId = null;
        SaleNumber = null;
        foreach (var e in _entries.OrderBy(e => e.OccurredAt).ThenBy(e => e.Id))
        {
            switch (e.Type)
            {
                case ReservationEntryType.Deposit:
                    held += e.Amount.Amount;
                    break;
                case ReservationEntryType.Refund:
                    held -= e.Amount.Amount;
                    break;
                case ReservationEntryType.Kept:
                    held -= e.Amount.Amount;
                    kept += e.Amount.Amount;
                    break;
                case ReservationEntryType.PickedUp:
                    held -= e.Amount.Amount;
                    Status = ReservationStatus.PickedUp;
                    (SaleId, SaleNumber) = (e.SaleId, e.Number);
                    break;
                case ReservationEntryType.PickUpVoided:
                    held += e.Amount.Amount;
                    Status = ReservationStatus.Open;
                    SaleId = null;
                    SaleNumber = null;
                    break;
                case ReservationEntryType.Cancelled:
                    Status = ReservationStatus.Cancelled;
                    break;
                case ReservationEntryType.NewDate:
                    Date = e.Date ?? Date;
                    break;
            }

            UpdatedAt = e.OccurredAt;
        }

        Balance = new Money(held);
        Kept = new Money(kept);
    }

    public static string EntryName(ReservationEntryType type) => type switch
    {
        ReservationEntryType.Deposit => "Deposit",
        ReservationEntryType.Refund => "Refund",
        ReservationEntryType.Kept => "Kept by the store",
        ReservationEntryType.PickedUp => "Picked up",
        ReservationEntryType.PickUpVoided => "Pick-up sale voided",
        ReservationEntryType.Cancelled => "Cancelled",
        _ => "New date",
    };
}

using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Gadgets;

public enum InstallmentEntryType
{
    /// <summary>The lender paid the store. Its fee is part of <see cref="InstallmentEntry.Amount"/>.</summary>
    Received = 1,

    /// <summary>A recorded payment was wrong.</summary>
    Undone = 2,

    /// <summary>The sale was voided or items came back: the lender owes less.</summary>
    Reduced = 3,
}

public sealed class InstallmentEntry
{
    /// <param name="amount">What the lender no longer owes (money received plus its fee).</param>
    public InstallmentEntry(Guid id, InstallmentEntryType type, Guid deviceId, Guid userId, string? userName, DateTimeOffset occurredAt, Money amount,
        Money fee = default, string? reference = null, DateOnly? paidOn = null, Guid? undoes = null, string? note = null)
    {
        Id = Guard.NotEmpty(id, nameof(id));
        Type = Enum.IsDefined(type) ? type : throw new DomainException("Unknown lender record.");
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        UserId = Guard.NotEmpty(userId, nameof(userId));
        UserName = Guard.Optional(userName, "User", 100);
        OccurredAt = Guard.Utc(occurredAt, nameof(occurredAt));
        if (amount <= Money.Zero || amount.Amount != decimal.Round(amount.Amount, 2))
        {
            throw new DomainException("Enter the amount in pesos and centavos.");
        }

        if (fee.IsNegative || fee > amount || fee.Amount != decimal.Round(fee.Amount, 2))
        {
            throw new DomainException("The lender's fee can't be more than the amount.");
        }

        Amount = amount;
        Fee = fee;
        Reference = Guard.Optional(reference, "Reference", 60);
        PaidOn = paidOn;
        Undoes = undoes;
        Note = Guard.Optional(note, "Note", 300);
    }

    private InstallmentEntry() { }

    public Guid Id { get; private set; }

    public InstallmentEntryType Type { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid UserId { get; private set; }

    public string? UserName { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public Money Amount { get; private set; }

    public Money Fee { get; private set; }

    public string? Reference { get; private set; }

    public DateOnly? PaidOn { get; private set; }

    /// <summary>The payment an <see cref="InstallmentEntryType.Undone"/> entry takes back.</summary>
    public Guid? Undoes { get; private set; }

    public string? Note { get; private set; }
}

/// <summary>
/// Part of a sale a bank or lender pays the store later (docs/SPRINT-14.md §5). The customer pays the lender; the app only
/// keeps what the lender still owes the store. Nothing here talks to a bank.
/// </summary>
public sealed class Installment : Entity, ITenantOwned
{
    public const int MaxMonths = 60;

    private readonly List<InstallmentEntry> _entries = [];

    public Installment(Guid id, Guid tenantId, Guid branchId, Guid deviceId, Guid saleId, string saleNumber, string lender, int months,
        string approvalCode, Money amount, string? customerName, DateTimeOffset soldAt)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        SaleId = Guard.NotEmpty(saleId, nameof(saleId));
        SaleNumber = Guard.Required(saleNumber, "Sale number", 40);
        Lender = Guard.Required(lender, "Bank or lender", 60);
        Months = CheckMonths(months);
        ApprovalCode = Guard.Required(approvalCode, "Approval code", 40);
        Amount = amount > Money.Zero ? amount : throw new DomainException("Enter the installment amount.");
        CustomerName = Guard.Optional(customerName, "Customer name", 100);
        SoldAt = Guard.Utc(soldAt, nameof(soldAt));
        UpdatedAt = SoldAt;
        Balance = amount;
    }

    private Installment() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid SaleId { get; private set; }

    public string SaleNumber { get; private set; } = null!;

    public string Lender { get; private set; } = null!;

    public int Months { get; private set; }

    public string ApprovalCode { get; private set; } = null!;

    public Money Amount { get; private set; }

    public string? CustomerName { get; private set; }

    public DateTimeOffset SoldAt { get; private set; }

    /// <summary>What the lender still owes the store.</summary>
    public Money Balance { get; private set; }

    public Money Fees { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public long RowVersion { get; private set; } = 1;

    public IReadOnlyList<InstallmentEntry> Entries => _entries;

    public static int CheckMonths(int months) =>
        months is < 0 or > MaxMonths ? throw new DomainException($"Months are 0 (pay in full later) to {MaxMonths}.") : months;

    /// <summary>As printed on the receipt and kept with the payment.</summary>
    public static string Describe(string lender, int months, string approvalCode) =>
        $"{lender}{(months > 0 ? $", {months} {(months == 1 ? "month" : "months")}" : string.Empty)}, approval {approvalCode}";

    public void Check(InstallmentEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Type == InstallmentEntryType.Undone)
        {
            if (_entries.All(e => e.Id != entry.Undoes || e.Type != InstallmentEntryType.Received) || _entries.Any(e => e.Undoes == entry.Undoes))
            {
                throw new DomainException("That payment was already taken back.");
            }

            return;
        }

        if (entry.Amount > Balance)
        {
            throw new DomainException($"{Lender} owes only ₱{Balance.Amount:#,##0.00} for this sale.");
        }
    }

    public bool Apply(InstallmentEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_entries.Any(e => e.Id == entry.Id))
        {
            return false;
        }

        _entries.Add(entry);
        var undone = _entries.Where(e => e.Type == InstallmentEntryType.Undone).Select(e => e.Undoes).ToHashSet();
        var counted = _entries.Where(e => e.Type != InstallmentEntryType.Undone && !undone.Contains(e.Id)).ToList();
        Balance = new Money(Amount.Amount - counted.Sum(e => e.Amount.Amount));
        Fees = new Money(counted.Sum(e => e.Fee.Amount));
        UpdatedAt = _entries.Max(e => e.OccurredAt);
        RowVersion++;
        return true;
    }
}

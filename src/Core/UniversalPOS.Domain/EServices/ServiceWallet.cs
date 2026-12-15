using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.EServices;

/// <summary>Kinds of wallet ledger lines. Positive amounts add to the float, negative ones take from it.</summary>
public enum ServiceWalletEntryType
{
    /// <summary>Money put into the store wallet (from the drawer, bank or owner; positive).</summary>
    TopUp = 1,

    /// <summary>Money taken out of the store wallet to cash or bank (negative).</summary>
    Withdraw = 2,

    /// <summary>A service: cash-in, bank, load and bills take from the float; cash-out adds to it.</summary>
    Service = 3,

    /// <summary>A voided service puts the float back (references the service line).</summary>
    ServiceVoid = 4,

    /// <summary>Reconciliation with what the wallet app shows, with a reason (either sign).</summary>
    Adjustment = 5,
}

/// <summary>Where wallet top-up money came from or withdrawn money went.</summary>
public enum ServiceFloatSource
{
    /// <summary>Cash from or to this terminal's drawer: recorded with a cash out or cash in slip.</summary>
    Drawer = 1,

    /// <summary>Bank, owner's pocket, another wallet: the drawer is not touched.</summary>
    Outside = 2,
}

/// <summary>
/// One store wallet's float at one store (store GCash, load wallet …): a projection of <see cref="ServiceWalletEntry"/> lines,
/// changed only by <see cref="Post"/> in the same transaction that adds the line. It may go below zero when the store did
/// not record a top-up; Home then warns.
/// </summary>
public sealed class ServiceWallet : Entity, ITenantOwned
{
    public ServiceWallet(Guid id, Guid tenantId, Guid branchId, string code, DateTimeOffset now)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        Code = Guard.Code(code, "Wallet code");
        UpdatedAt = Guard.Utc(now, nameof(now));
    }

    private ServiceWallet() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public string Code { get; private set; } = null!;

    public Money Balance { get; private set; }

    /// <summary>Lines applied; must equal the ledger count for this wallet.</summary>
    public long EntryCount { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public long RowVersion { get; private set; } = 1;

    /// <summary>Adds a line to the wallet ledger and moves the balance. The caller saves both in one transaction.</summary>
    public ServiceWalletEntry Post(Guid entryId, Guid deviceId, Guid userId, ServiceWalletEntryType type, Money amount, string referenceType,
        Guid? referenceId, string? referenceNumber, string? reason, DateTimeOffset occurredAt, Guid? approvedBy)
    {
        var after = Balance + amount;
        var line = new ServiceWalletEntry(entryId, TenantId, BranchId, Id, deviceId, userId, type, amount, after, referenceType, referenceId,
            referenceNumber, reason, occurredAt, approvedBy);
        Balance = after;
        EntryCount++;
        UpdatedAt = occurredAt;
        RowVersion++;
        return line;
    }
}

/// <summary>An append-only wallet ledger line. Never changed or deleted.</summary>
public sealed class ServiceWalletEntry : Entity, ITenantOwned
{
    internal ServiceWalletEntry(Guid id, Guid tenantId, Guid branchId, Guid walletId, Guid deviceId, Guid userId, ServiceWalletEntryType type,
        Money amount, Money balanceAfter, string referenceType, Guid? referenceId, string? referenceNumber, string? reason,
        DateTimeOffset occurredAt, Guid? approvedBy)
        : base(id)
    {
        TenantId = tenantId;
        BranchId = branchId;
        WalletId = walletId;
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        UserId = Guard.NotEmpty(userId, nameof(userId));
        if (!Enum.IsDefined(type))
        {
            throw new DomainException("Unknown wallet line type.");
        }

        if (amount.Amount != decimal.Round(amount.Amount, 2))
        {
            throw new DomainException("Enter the amount in pesos and centavos.");
        }

        var ok = type switch
        {
            ServiceWalletEntryType.TopUp => amount > Money.Zero,
            ServiceWalletEntryType.Withdraw => amount < Money.Zero,
            ServiceWalletEntryType.Adjustment => amount != Money.Zero,
            _ => true,
        };
        if (!ok)
        {
            throw new DomainException(type == ServiceWalletEntryType.Adjustment ? "The difference can't be zero." : "The amount must be more than zero.");
        }

        Type = type;
        Amount = amount;
        BalanceAfter = balanceAfter;
        ReferenceType = Guard.Required(referenceType, "Reference type", 30);
        ReferenceId = referenceId;
        ReferenceNumber = Guard.Optional(referenceNumber, "Reference number", 40);
        Reason = Guard.Optional(reason, "Reason", 200);
        if (type == ServiceWalletEntryType.Adjustment && Reason is null)
        {
            throw new DomainException("Enter the reason for the difference.");
        }

        OccurredAt = Guard.Utc(occurredAt, nameof(occurredAt));
        ApprovedBy = approvedBy;
    }

    private ServiceWalletEntry() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid WalletId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid UserId { get; private set; }

    public ServiceWalletEntryType Type { get; private set; }

    /// <summary>Signed: positive adds to the float, negative takes from it.</summary>
    public Money Amount { get; private set; }

    public Money BalanceAfter { get; private set; }

    /// <summary>"service", "service_void", "topup", "withdraw" or "reconcile".</summary>
    public string ReferenceType { get; private set; } = null!;

    public Guid? ReferenceId { get; private set; }

    public string? ReferenceNumber { get; private set; }

    public string? Reason { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public Guid? ApprovedBy { get; private set; }
}

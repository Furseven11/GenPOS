using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Customers;

/// <summary>Kinds of customer ledger lines. Positive amounts raise what the customer owes, negative ones lower it.</summary>
public enum CustomerTransactionType
{
    /// <summary>Part of a sale charged to the account (positive).</summary>
    Charge = 1,

    /// <summary>Money received from the customer (negative).</summary>
    Payment = 2,

    /// <summary>A voided credit sale (negative; references the charge).</summary>
    ChargeReversal = 3,

    /// <summary>A voided payment (positive; references the payment line).</summary>
    PaymentReversal = 4,

    /// <summary>Manager correction or opening balance, with a reason (either sign).</summary>
    Adjustment = 5,
}

/// <summary>What a ledger line came from, e.g. ("sale", id, "SAL-…").</summary>
public sealed record CustomerReference(string Type, Guid? Id, string? Number);

/// <summary>
/// One customer's balance at one store: a projection of <see cref="CustomerTransaction"/>s, changed only by
/// <see cref="Post"/> in the same transaction that adds the line. A negative balance is an advance (money paid ahead).
/// </summary>
public sealed class CustomerAccount : Entity, ITenantOwned
{
    public CustomerAccount(Guid id, Guid tenantId, Guid branchId, Guid customerId, DateTimeOffset now)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        CustomerId = Guard.NotEmpty(customerId, nameof(customerId));
        UpdatedAt = Guard.Utc(now, nameof(now));
    }

    private CustomerAccount() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid CustomerId { get; private set; }

    /// <summary>What the customer owes; below zero it is an advance.</summary>
    public Money Balance { get; private set; }

    /// <summary>Utang still owed (never negative).</summary>
    public Money Owed => Balance.IsNegative ? Money.Zero : Balance;

    /// <summary>Money paid ahead (never negative).</summary>
    public Money Advance => Balance.IsNegative ? -Balance : Money.Zero;

    public DateTimeOffset? LastChargeAt { get; private set; }

    public DateTimeOffset? LastPaymentAt { get; private set; }

    /// <summary>Lines applied; must equal the ledger count for this customer and store.</summary>
    public long TransactionCount { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public long RowVersion { get; private set; } = 1;

    /// <summary>Adds a line to the ledger and moves the balance. The caller saves both in one transaction.</summary>
    public CustomerTransaction Post(Guid transactionId, Guid deviceId, Guid userId, CustomerTransactionType type, Money amount,
        CustomerReference reference, string? reason, Guid? reversalOfId, DateOnly? dueDate, DateTimeOffset occurredAt, Guid? approvedBy)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var after = Balance + amount;
        var line = new CustomerTransaction(transactionId, TenantId, BranchId, CustomerId, deviceId, userId, type, amount, after, reference,
            reason, reversalOfId, dueDate, occurredAt, approvedBy);
        Balance = after;
        TransactionCount++;
        switch (type)
        {
            case CustomerTransactionType.Charge:
                LastChargeAt = occurredAt;
                break;
            case CustomerTransactionType.Payment:
                LastPaymentAt = occurredAt;
                break;
        }

        UpdatedAt = occurredAt;
        RowVersion++;
        return line;
    }
}

/// <summary>An append-only customer ledger line. Never changed or deleted; mistakes get a reversal line.</summary>
public sealed class CustomerTransaction : Entity, ITenantOwned
{
    internal CustomerTransaction(Guid id, Guid tenantId, Guid branchId, Guid customerId, Guid deviceId, Guid userId,
        CustomerTransactionType type, Money amount, Money balanceAfter, CustomerReference reference, string? reason, Guid? reversalOfId,
        DateOnly? dueDate, DateTimeOffset occurredAt, Guid? approvedBy)
        : base(id)
    {
        TenantId = tenantId;
        BranchId = branchId;
        CustomerId = customerId;
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        UserId = Guard.NotEmpty(userId, nameof(userId));
        if (!Enum.IsDefined(type))
        {
            throw new DomainException("Unknown ledger line type.");
        }

        Type = type;
        CheckSign(type, amount);
        Amount = amount;
        BalanceAfter = balanceAfter;
        ReferenceType = Guard.Required(reference.Type, "Reference type", 30);
        ReferenceId = reference.Id;
        ReferenceNumber = Guard.Optional(reference.Number, "Reference number", 40);
        Reason = Guard.Optional(reason, "Reason", 200);
        if (type == CustomerTransactionType.Adjustment && Reason is null)
        {
            throw new DomainException("Enter the reason for the adjustment.");
        }

        if (type is CustomerTransactionType.ChargeReversal or CustomerTransactionType.PaymentReversal && reversalOfId is null)
        {
            throw new DomainException("A reversal must name the line it reverses.");
        }

        ReversalOfId = reversalOfId;
        DueDate = dueDate;
        OccurredAt = Guard.Utc(occurredAt, nameof(occurredAt));
        ApprovedBy = approvedBy;
    }

    private CustomerTransaction() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid CustomerId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid UserId { get; private set; }

    public CustomerTransactionType Type { get; private set; }

    /// <summary>Signed: positive raises the balance, negative lowers it.</summary>
    public Money Amount { get; private set; }

    /// <summary>The account balance right after this line (for receipts and statements).</summary>
    public Money BalanceAfter { get; private set; }

    public string ReferenceType { get; private set; } = null!;

    public Guid? ReferenceId { get; private set; }

    public string? ReferenceNumber { get; private set; }

    public string? Reason { get; private set; }

    public Guid? ReversalOfId { get; private set; }

    /// <summary>Charges of customers with terms: the day the charge falls due (store-local).</summary>
    public DateOnly? DueDate { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>Manager who approved an over-limit charge, a payment void or an adjustment.</summary>
    public Guid? ApprovedBy { get; private set; }

    private static void CheckSign(CustomerTransactionType type, Money amount)
    {
        var ok = type switch
        {
            CustomerTransactionType.Charge or CustomerTransactionType.PaymentReversal => amount > Money.Zero,
            CustomerTransactionType.Payment or CustomerTransactionType.ChargeReversal => amount < Money.Zero,
            _ => amount != Money.Zero,
        };
        if (!ok)
        {
            throw new DomainException(type == CustomerTransactionType.Adjustment
                ? "An adjustment can't be zero."
                : "The amount must be more than zero.");
        }
    }
}

public enum CustomerPaymentStatus
{
    Received = 1,
    Voided = 2,
}

/// <summary>Money a customer paid on account (full, partial or ahead). Gets a <c>PAY-…</c> number and a payment slip.</summary>
public sealed class CustomerPayment : Entity, ITenantOwned
{
    public CustomerPayment(Guid id, Guid tenantId, Guid branchId, Guid deviceId, Guid userId, Guid customerId, string number,
        string methodCode, string methodName, bool isCash, Money amount, Money tendered, string? reference, string? remarks,
        DateTimeOffset occurredAt)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        UserId = Guard.NotEmpty(userId, nameof(userId));
        CustomerId = Guard.NotEmpty(customerId, nameof(customerId));
        Number = Guard.Required(number, "Payment number", 40);
        MethodCode = Guard.Code(methodCode, "Payment method");
        MethodName = Guard.Required(methodName, "Payment method", 50);
        if (amount <= Money.Zero)
        {
            throw new DomainException("The payment must be more than zero.");
        }

        if (amount.Amount != decimal.Round(amount.Amount, 2))
        {
            throw new DomainException("Enter the payment in pesos and centavos.");
        }

        if (!isCash && tendered != Money.Zero && tendered != amount)
        {
            throw new DomainException($"{MethodName}: the amount given must equal the payment.");
        }

        if (isCash && tendered != Money.Zero && tendered < amount)
        {
            throw new DomainException("The cash given is less than the payment.");
        }

        Amount = amount;
        Tendered = tendered == Money.Zero ? amount : tendered;
        Change = Tendered - amount;
        Reference = Guard.Optional(reference, "Reference", 60);
        Remarks = Guard.Optional(remarks, "Remarks", 200);
        OccurredAt = Guard.Utc(occurredAt, nameof(occurredAt));
        Status = CustomerPaymentStatus.Received;
    }

    private CustomerPayment() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid UserId { get; private set; }

    public Guid CustomerId { get; private set; }

    public string Number { get; private set; } = null!;

    public string MethodCode { get; private set; } = null!;

    public string MethodName { get; private set; } = null!;

    /// <summary>Applied to the account.</summary>
    public Money Amount { get; private set; }

    public Money Tendered { get; private set; }

    public Money Change { get; private set; }

    public string? Reference { get; private set; }

    public string? Remarks { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public CustomerPaymentStatus Status { get; private set; }

    public Guid? VoidId { get; private set; }

    public long RowVersion { get; private set; } = 1;

    public void MarkVoided(Guid voidId)
    {
        if (Status != CustomerPaymentStatus.Received)
        {
            throw new DomainException("This payment is already voided.");
        }

        VoidId = Guard.NotEmpty(voidId, nameof(voidId));
        Status = CustomerPaymentStatus.Voided;
        RowVersion++;
    }
}

/// <summary>Cancels a customer payment (same day, manager). The payment stays; a payment reversal line restores the balance.</summary>
public sealed class CustomerPaymentVoid : Entity, ITenantOwned
{
    public CustomerPaymentVoid(Guid id, Guid tenantId, Guid branchId, Guid deviceId, Guid userId, string number, Guid paymentId,
        string paymentNumber, string reason, DateTimeOffset occurredAt, Guid? approvedBy)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        UserId = Guard.NotEmpty(userId, nameof(userId));
        Number = Guard.Required(number, "Void number", 40);
        PaymentId = Guard.NotEmpty(paymentId, nameof(paymentId));
        PaymentNumber = Guard.Required(paymentNumber, "Payment number", 40);
        Reason = Guard.Required(reason, "Reason", 200);
        OccurredAt = Guard.Utc(occurredAt, nameof(occurredAt));
        ApprovedBy = approvedBy;
    }

    private CustomerPaymentVoid() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid UserId { get; private set; }

    public string Number { get; private set; } = null!;

    public Guid PaymentId { get; private set; }

    public string PaymentNumber { get; private set; } = null!;

    public string Reason { get; private set; } = null!;

    public DateTimeOffset OccurredAt { get; private set; }

    public Guid? ApprovedBy { get; private set; }
}

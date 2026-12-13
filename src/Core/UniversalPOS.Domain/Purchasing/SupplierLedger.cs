using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Purchasing;

/// <summary>Kinds of supplier ledger lines. Positive amounts raise what the store owes, negative ones lower it.</summary>
public enum SupplierTransactionType
{
    /// <summary>A posted delivery bought on terms or paid now (positive; a payment line follows when paid now).</summary>
    Delivery = 1,

    /// <summary>Money paid to the supplier (negative).</summary>
    Payment = 2,

    /// <summary>A reversed delivery (negative; references the delivery line).</summary>
    DeliveryReversal = 3,

    /// <summary>A voided payment (positive; references the payment line).</summary>
    PaymentReversal = 4,

    /// <summary>Opening balance or correction with a reason (either sign).</summary>
    Adjustment = 5,
}

/// <summary>What a supplier ledger line came from, e.g. ("delivery", id, "DEL-…").</summary>
public sealed record SupplierReference(string Type, Guid? Id, string? Number);

/// <summary>
/// What one store owes one supplier: a projection of <see cref="SupplierTransaction"/>s, changed only by <see cref="Post"/>
/// in the same transaction that adds the line. Below zero = the store paid ahead.
/// </summary>
public sealed class SupplierAccount : Entity, ITenantOwned
{
    public SupplierAccount(Guid id, Guid tenantId, Guid branchId, Guid supplierId, DateTimeOffset now)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        SupplierId = Guard.NotEmpty(supplierId, nameof(supplierId));
        UpdatedAt = Guard.Utc(now, nameof(now));
    }

    private SupplierAccount() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid SupplierId { get; private set; }

    /// <summary>What the store owes the supplier; below zero it is an advance.</summary>
    public Money Balance { get; private set; }

    public DateTimeOffset? LastDeliveryAt { get; private set; }

    public DateTimeOffset? LastPaymentAt { get; private set; }

    public long TransactionCount { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public long RowVersion { get; private set; } = 1;

    /// <summary>Adds a ledger line and moves the balance. The caller saves both in one transaction.</summary>
    public SupplierTransaction Post(Guid transactionId, Guid deviceId, Guid userId, SupplierTransactionType type, Money amount,
        SupplierReference reference, string? methodCode, string? methodName, string? note, Guid? reversalOfId, DateOnly? dueDate,
        Guid? cashMovementId, DateTimeOffset occurredAt, Guid? approvedBy)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var after = Balance + amount;
        var line = new SupplierTransaction(transactionId, TenantId, BranchId, SupplierId, deviceId, userId, type, amount, after, reference, methodCode,
            methodName, note, reversalOfId, dueDate, cashMovementId, occurredAt, approvedBy);
        Balance = after;
        TransactionCount++;
        if (type == SupplierTransactionType.Delivery)
        {
            LastDeliveryAt = occurredAt;
        }
        else if (type == SupplierTransactionType.Payment)
        {
            LastPaymentAt = occurredAt;
        }

        UpdatedAt = occurredAt;
        RowVersion++;
        return line;
    }
}

/// <summary>An append-only supplier ledger line. Never changed or deleted; mistakes get a reversal line.</summary>
public sealed class SupplierTransaction : Entity, ITenantOwned
{
    internal SupplierTransaction(Guid id, Guid tenantId, Guid branchId, Guid supplierId, Guid deviceId, Guid userId, SupplierTransactionType type,
        Money amount, Money balanceAfter, SupplierReference reference, string? methodCode, string? methodName, string? note, Guid? reversalOfId,
        DateOnly? dueDate, Guid? cashMovementId, DateTimeOffset occurredAt, Guid? approvedBy)
        : base(id)
    {
        TenantId = tenantId;
        BranchId = branchId;
        SupplierId = supplierId;
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        UserId = Guard.NotEmpty(userId, nameof(userId));
        if (!Enum.IsDefined(type))
        {
            throw new DomainException("Unknown ledger line type.");
        }

        Type = type;
        var ok = type switch
        {
            SupplierTransactionType.Delivery or SupplierTransactionType.PaymentReversal => amount > Money.Zero,
            SupplierTransactionType.Payment or SupplierTransactionType.DeliveryReversal => amount < Money.Zero,
            _ => amount != Money.Zero,
        };
        if (!ok)
        {
            throw new DomainException(type == SupplierTransactionType.Adjustment ? "An adjustment can't be zero." : "The amount must be more than zero.");
        }

        Amount = amount;
        BalanceAfter = balanceAfter;
        ReferenceType = Guard.Required(reference.Type, "Reference type", 30);
        ReferenceId = reference.Id;
        ReferenceNumber = Guard.Optional(reference.Number, "Reference number", 40);
        MethodCode = Guard.Optional(methodCode, "Payment method", 20);
        MethodName = Guard.Optional(methodName, "Payment method name", 50);
        if (type == SupplierTransactionType.Payment && MethodCode is null)
        {
            throw new DomainException("Choose how the supplier was paid.");
        }

        Note = Guard.Optional(note, "Note", 200);
        if (type == SupplierTransactionType.Adjustment && Note is null)
        {
            throw new DomainException("Enter the reason for the adjustment.");
        }

        if (type is SupplierTransactionType.DeliveryReversal or SupplierTransactionType.PaymentReversal && reversalOfId is null)
        {
            throw new DomainException("A reversal must name the line it reverses.");
        }

        ReversalOfId = reversalOfId;
        DueDate = dueDate;
        CashMovementId = cashMovementId;
        OccurredAt = Guard.Utc(occurredAt, nameof(occurredAt));
        ApprovedBy = approvedBy;
    }

    private SupplierTransaction() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid SupplierId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid UserId { get; private set; }

    public SupplierTransactionType Type { get; private set; }

    /// <summary>Signed: positive raises what the store owes, negative lowers it.</summary>
    public Money Amount { get; private set; }

    public Money BalanceAfter { get; private set; }

    public string ReferenceType { get; private set; } = null!;

    public Guid? ReferenceId { get; private set; }

    public string? ReferenceNumber { get; private set; }

    /// <summary>Payments: how the supplier was paid (CASH, GCASH, BANK …).</summary>
    public string? MethodCode { get; private set; }

    public string? MethodName { get; private set; }

    public string? Note { get; private set; }

    public Guid? ReversalOfId { get; private set; }

    /// <summary>Deliveries on terms: the day the delivery falls due (store-local).</summary>
    public DateOnly? DueDate { get; private set; }

    /// <summary>Payments from the drawer: the cash out recorded with it.</summary>
    public Guid? CashMovementId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public Guid? ApprovedBy { get; private set; }
}

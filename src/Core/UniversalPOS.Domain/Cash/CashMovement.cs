using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Cash;

/// <summary>What moved money in or out of the drawer (or touched it, for a no-sale open).</summary>
public enum CashMovementKind
{
    Sale = 1,
    SaleVoid = 2,
    Return = 3,
    Payment = 4,
    PaymentVoid = 5,
    CashIn = 6,
    CashOut = 7,
    NoSale = 8,

    /// <summary>Cash taken for an e-wallet/load/bills service: the customer's money passing through (Sprint 08d). Not a sale.</summary>
    ServiceIn = 9,

    /// <summary>Cash given for an e-wallet cash-out, or back when a service is voided (Sprint 08d).</summary>
    ServiceOut = 10,
}

/// <summary>Why cash was put in or taken out.</summary>
public enum CashReason
{
    ChangeFund = 1,
    Pickup = 2,
    Expense = 3,
    Other = 4,

    /// <summary>Paying a supplier from the drawer (Sprint 08).</summary>
    SupplierPayment = 5,

    /// <summary>Topping up or withdrawing a service wallet (store GCash, load wallet …) through the drawer (Sprint 08d).</summary>
    ServiceFloat = 6,

    /// <summary>A cash tip taken with a food bill (Sprint 08e Step 3): not a sale, kept for the staff.</summary>
    Tip = 7,
}

/// <summary>
/// An append-only drawer effect of one document in a shift, per payment method: money in is positive, money out
/// negative. Non-cash methods are kept too (for the method breakdown) but do not change the expected cash.
/// </summary>
public sealed class CashMovement : Entity, ITenantOwned
{
    public CashMovement(Guid id, Guid tenantId, Guid branchId, Guid deviceId, Guid sessionId, Guid userId, CashMovementKind kind,
        Guid documentId, string documentNumber, string methodCode, string methodName, bool isCash, Money amount, DateTimeOffset occurredAt,
        CashReason? reason = null, string? note = null, Guid? approvedBy = null)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        SessionId = Guard.NotEmpty(sessionId, nameof(sessionId));
        UserId = Guard.NotEmpty(userId, nameof(userId));
        DocumentId = Guard.NotEmpty(documentId, nameof(documentId));
        DocumentNumber = Guard.Required(documentNumber, "Document number", 40);
        MethodCode = Guard.Required(methodCode, "Payment method", 20);
        MethodName = Guard.Required(methodName, "Payment method", 50);
        Note = Guard.Optional(note, "Note", 200);
        if (amount.Amount != decimal.Round(amount.Amount, 2))
        {
            throw new DomainException("Enter the amount in pesos and centavos.");
        }

        switch (kind)
        {
            case CashMovementKind.Sale or CashMovementKind.Payment when amount.IsNegative:
                throw new DomainException("Money taken in can't be negative.");
            case CashMovementKind.SaleVoid or CashMovementKind.Return or CashMovementKind.PaymentVoid when amount > Money.Zero:
                throw new DomainException("Money given back can't be positive.");
            case CashMovementKind.CashIn when amount <= Money.Zero || !isCash:
                throw new DomainException("Cash in must be more than zero.");
            case CashMovementKind.CashOut when amount >= Money.Zero || !isCash:
                throw new DomainException("Cash out must be more than zero.");
            case CashMovementKind.ServiceIn when amount <= Money.Zero || !isCash:
                throw new DomainException("Service cash in must be more than zero.");
            case CashMovementKind.ServiceOut when amount >= Money.Zero || !isCash:
                throw new DomainException("Service cash out must be more than zero.");
            case CashMovementKind.NoSale when amount != Money.Zero:
                throw new DomainException("Opening the drawer moves no money.");
        }

        if (kind is CashMovementKind.CashIn or CashMovementKind.CashOut && reason is null)
        {
            throw new DomainException("Choose why the cash goes in or out.");
        }

        if (kind is CashMovementKind.NoSale or CashMovementKind.CashOut && reason is not CashReason.Pickup && Note is null)
        {
            throw new DomainException(kind == CashMovementKind.NoSale ? "Enter why the drawer is opened." : "Enter a note for this cash out.");
        }

        Kind = kind;
        IsCash = isCash;
        Amount = amount;
        Reason = reason;
        ApprovedBy = approvedBy;
        OccurredAt = Guard.Utc(occurredAt, nameof(occurredAt));
    }

    private CashMovement() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid SessionId { get; private set; }

    public Guid UserId { get; private set; }

    public CashMovementKind Kind { get; private set; }

    public Guid DocumentId { get; private set; }

    public string DocumentNumber { get; private set; } = null!;

    public string MethodCode { get; private set; } = null!;

    public string MethodName { get; private set; } = null!;

    public bool IsCash { get; private set; }

    /// <summary>Signed: into the drawer positive, out negative.</summary>
    public Money Amount { get; private set; }

    public CashReason? Reason { get; private set; }

    public string? Note { get; private set; }

    public Guid? ApprovedBy { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }
}

using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Compliance;

/// <summary>
/// A handwritten BIR invoice given to the buyer in place of the one this counter printed, at the buyer's request (RR 16-2018,
/// RMO 24-2023). The counter's own sale stays as it is; the BIR summary deducts its amount, because the handwritten booklet
/// reports it. One per sale, never changed.
/// </summary>
public sealed class ManualInvoice : Entity, ITenantOwned
{
    public ManualInvoice(Guid id, Guid tenantId, Guid branchId, Guid deviceId, Guid saleId, string saleNumber, string? originalNumber,
        string manualNumber, DateOnly manualDate, Money amount, Money vatAmount, string reason, Guid userId, Guid? approvedBy,
        DateTimeOffset occurredAt)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        SaleId = Guard.NotEmpty(saleId, nameof(saleId));
        SaleNumber = Guard.Required(saleNumber, "Sale number", 40);
        OriginalNumber = Guard.Optional(originalNumber, "Original number", 20);
        ManualNumber = Guard.Required(manualNumber, "Handwritten number", 40);
        ManualDate = manualDate;
        if (amount.Amount <= 0 || vatAmount.Amount < 0 || vatAmount.Amount >= amount.Amount)
        {
            throw new DomainException("This sale has no amount to replace.");
        }

        Amount = amount;
        VatAmount = vatAmount;
        Reason = Guard.Required(reason, "Reason", 200);
        UserId = Guard.NotEmpty(userId, nameof(userId));
        ApprovedBy = approvedBy;
        OccurredAt = Guard.Utc(occurredAt, nameof(occurredAt));
    }

    private ManualInvoice() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid SaleId { get; private set; }

    public string SaleNumber { get; private set; } = null!;

    /// <summary>The number this counter printed on the sale.</summary>
    public string? OriginalNumber { get; private set; }

    /// <summary>The number on the handwritten booklet.</summary>
    public string ManualNumber { get; private set; } = null!;

    public DateOnly ManualDate { get; private set; }

    /// <summary>Total of the replaced sale.</summary>
    public Money Amount { get; private set; }

    public Money VatAmount { get; private set; }

    public string Reason { get; private set; } = null!;

    public Guid UserId { get; private set; }

    public Guid? ApprovedBy { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }
}

using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Inventory;

public enum StockMovementType
{
    Opening = 1,
    Receipt = 2,
    AdjustmentIn = 3,
    AdjustmentOut = 4,
    ConversionOut = 5,
    ConversionIn = 6,
    CountVariance = 7,

    /// <summary>Stock out on sale (Sprint 05).</summary>
    Sale = 8,

    /// <summary>Stock back from a customer return (Sprint 06).</summary>
    Return = 9,

    /// <summary>Ingredient used by a menu item's recipe on a paid sale (Sprint 12).</summary>
    Ingredient = 10,

    /// <summary>Left for another store of the business (Sprint 13).</summary>
    TransferOut = 11,

    /// <summary>Arrived from another store; negative when a receipt is taken back.</summary>
    TransferIn = 12,

    /// <summary>Back into the sending store: the transfer was cancelled, or the goods never left.</summary>
    TransferBack = 13,

    /// <summary>A unit or part given free under warranty (Sprint 14).</summary>
    WarrantyOut = 14,

    /// <summary>A unit back in stock from a warranty claim with the supplier (Sprint 14).</summary>
    WarrantyIn = 15,
}

public enum AdjustmentReason
{
    Found = 1,
    Damage = 2,
    Spoilage = 3,
    Expired = 4,
    TheftOrLoss = 5,
    OwnUse = 6,
    Other = 7,
}

/// <summary>
/// One line of the append-only stock ledger: a change of one product's stock in one service of one branch, in base units.
/// Never changed or deleted; a mistake is corrected by a new movement with the opposite quantity that points at the
/// original through <see cref="ReversalOfId"/>.
/// </summary>
public sealed class StockMovement : Entity, ITenantOwned
{
    public StockMovement(Guid id, Guid tenantId, Guid branchId, Guid deviceId, Guid userId, Guid productId, BusinessArea area, StockMovementType type,
        Quantity quantityDelta, Guid unitId, Quantity quantityEntered, Money unitCost, Guid? documentId, AdjustmentReason? reason,
        Guid? reversalOfId, DateTimeOffset occurredAt, Guid? approvedBy = null)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        DeviceId = Guard.NotEmpty(deviceId, nameof(deviceId));
        UserId = Guard.NotEmpty(userId, nameof(userId));
        ProductId = Guard.NotEmpty(productId, nameof(productId));
        UnitId = Guard.NotEmpty(unitId, nameof(unitId));
        Area = ServiceRules.IsOne(area) ? area : throw new DomainException("Stock belongs to one service.");
        if (!Enum.IsDefined(type))
        {
            throw new DomainException("Unknown movement type.");
        }

        if (quantityDelta == Quantity.Zero)
        {
            throw new DomainException("A stock movement must change the quantity.");
        }

        if (unitCost.IsNegative)
        {
            throw new DomainException("A cost can't be negative.");
        }

        Type = type;
        QuantityDelta = quantityDelta;
        QuantityEntered = quantityEntered;
        UnitCost = unitCost;
        CostAmount = new Money(quantityDelta.Value * unitCost.Amount);
        DocumentId = documentId;
        Reason = reason;
        ReversalOfId = reversalOfId;
        OccurredAt = Guard.Utc(occurredAt, nameof(occurredAt));
        ApprovedBy = approvedBy;
    }

    private StockMovement() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid DeviceId { get; private set; }

    public Guid UserId { get; private set; }

    public Guid ProductId { get; private set; }

    /// <summary>The service whose stock changed (docs/SPRINT-39.md): always one.</summary>
    public BusinessArea Area { get; private set; }

    public StockMovementType Type { get; private set; }

    /// <summary>Change in base units: positive in, negative out.</summary>
    public Quantity QuantityDelta { get; private set; }

    /// <summary>Unit and quantity as the user entered them (e.g. 2 SACK), for display.</summary>
    public Guid UnitId { get; private set; }

    public Quantity QuantityEntered { get; private set; }

    /// <summary>Cost of one base unit used for this movement.</summary>
    public Money UnitCost { get; private set; }

    /// <summary><see cref="QuantityDelta"/> × <see cref="UnitCost"/>: positive adds value, negative removes it.</summary>
    public Money CostAmount { get; private set; }

    public Guid? DocumentId { get; private set; }

    public AdjustmentReason? Reason { get; private set; }

    public Guid? ReversalOfId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public Guid? ApprovedBy { get; private set; }
}

using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Inventory;

/// <summary>
/// What one delivery line (or opening stock line) brought in and at what cost. Kept so batch (FIFO) cost reports can
/// be added later; the cost used for stock value and cost of sales is the weighted average on <see cref="StockBalance"/>.
/// </summary>
public sealed class CostLot : Entity, ITenantOwned
{
    public CostLot(Guid id, Guid tenantId, Guid branchId, Guid productId, Guid documentId, Guid movementId, Quantity quantity,
        Money unitCost, string? supplier, DateTimeOffset receivedAt)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        ProductId = Guard.NotEmpty(productId, nameof(productId));
        DocumentId = Guard.NotEmpty(documentId, nameof(documentId));
        MovementId = Guard.NotEmpty(movementId, nameof(movementId));
        Quantity = quantity;
        UnitCost = unitCost;
        Supplier = supplier;
        ReceivedAt = Guard.Utc(receivedAt, nameof(receivedAt));
    }

    private CostLot() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid ProductId { get; private set; }

    public Guid DocumentId { get; private set; }

    public Guid MovementId { get; private set; }

    /// <summary>Base units received.</summary>
    public Quantity Quantity { get; private set; }

    /// <summary>Cost of one base unit.</summary>
    public Money UnitCost { get; private set; }

    public string? Supplier { get; private set; }

    public DateTimeOffset ReceivedAt { get; private set; }

    /// <summary>True when the lot was cancelled by reversing its delivery.</summary>
    public bool IsReversed { get; private set; }

    public void MarkReversed() => IsReversed = true;
}

using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Food;

/// <summary>
/// Whether a menu item can be sold today at one store (Sprint 08e). One row per store and product, made the first time
/// the item is ticked; no row = available. A sold-out item can't be added to a cart. This is a store setting, not a
/// stock count (carinderia menus don't track servings).
/// </summary>
public sealed class MenuAvailability : Entity, IBranchOwned
{
    public MenuAvailability(Guid id, Guid tenantId, Guid branchId, Guid productId, bool available, DateTimeOffset changedAt, Guid? changedBy)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        ProductId = Guard.NotEmpty(productId, nameof(productId));
        Set(available, changedAt, changedBy);
    }

    private MenuAvailability() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid ProductId { get; private set; }

    public bool Available { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    public Guid? ChangedBy { get; private set; }

    public long RowVersion { get; private set; }

    public void Set(bool available, DateTimeOffset changedAt, Guid? changedBy)
    {
        Available = available;
        ChangedAt = Guard.Utc(changedAt, nameof(changedAt));
        ChangedBy = changedBy;
        RowVersion++;
    }
}

/// <summary>
/// One tick of a menu item available or sold out (Sprint 08e Step 4): append-only history for the sold-out times report.
/// <see cref="MenuAvailability"/> keeps only the current state.
/// </summary>
public sealed class MenuAvailabilityChange : Entity, IBranchOwned
{
    public MenuAvailabilityChange(Guid id, Guid tenantId, Guid branchId, Guid productId, bool available, DateTimeOffset changedAt, Guid? changedBy)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        ProductId = Guard.NotEmpty(productId, nameof(productId));
        Available = available;
        ChangedAt = Guard.Utc(changedAt, nameof(changedAt));
        ChangedBy = changedBy;
    }

    private MenuAvailabilityChange() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid ProductId { get; private set; }

    public bool Available { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    public Guid? ChangedBy { get; private set; }
}

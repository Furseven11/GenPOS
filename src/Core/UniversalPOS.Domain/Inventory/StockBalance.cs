using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Inventory;

public enum StockStatus
{
    InStock = 1,
    Low = 2,
    Out = 3,
}

/// <summary>
/// Stock of one product in one service of one branch (docs/SPRINT-39.md): a projection of the ledger, changed only together with a new
/// <see cref="StockMovement"/>. Cost is the weighted average of what is on hand.
/// </summary>
public sealed class StockBalance : Entity, ITenantOwned
{
    public StockBalance(Guid id, Guid tenantId, Guid branchId, Guid productId, BusinessArea area, DateTimeOffset now)
        : base(id)
    {
        TenantId = Guard.NotEmpty(tenantId, nameof(tenantId));
        BranchId = Guard.NotEmpty(branchId, nameof(branchId));
        ProductId = Guard.NotEmpty(productId, nameof(productId));
        Area = ServiceRules.IsOne(area) ? area : throw new DomainException("Stock belongs to one service.");
        UpdatedAt = Guard.Utc(now, nameof(now));
    }

    private StockBalance() { }

    public Guid TenantId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid ProductId { get; private set; }

    public BusinessArea Area { get; private set; }

    /// <summary>In base units. Only a sale may take it below zero.</summary>
    public Quantity OnHand { get; private set; }

    /// <summary>Weighted-average cost of one base unit.</summary>
    public Money AverageCost { get; private set; }

    public Money Value { get; private set; }

    /// <summary>Number of movements applied; must equal the ledger count for this product and store.</summary>
    public long MovementCount { get; private set; }

    /// <summary>Show as low stock at or below this quantity (base units). Zero = no reorder level.</summary>
    public Quantity ReorderLevel { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public long RowVersion { get; private set; } = 1;

    public StockStatus Status => StatusOf(OnHand.Value, ReorderLevel.Value);

    /// <summary>Out at zero or below; low at or below a reorder level that is set; otherwise in stock.</summary>
    public static StockStatus StatusOf(decimal onHand, decimal reorderLevel) =>
        onHand <= 0 ? StockStatus.Out
        : reorderLevel > 0 && onHand <= reorderLevel ? StockStatus.Low
        : StockStatus.InStock;

    /// <summary>Stock in at a known cost (opening stock, delivery, found stock, conversion output). Re-averages the cost.</summary>
    public void ReceiveIn(Quantity quantity, Money unitCost, DateTimeOffset now)
    {
        RequirePositive(quantity);
        if (unitCost.IsNegative)
        {
            throw new DomainException("A cost can't be negative.");
        }

        if (OnHand <= Quantity.Zero)
        {
            // Nothing (or less than nothing, after sales below zero) on hand: the new cost is the cost.
            AverageCost = unitCost;
        }
        else
        {
            var totalQty = OnHand.Value + quantity.Value;
            AverageCost = new Money((Value.Amount + quantity.Value * unitCost.Amount) / totalQty);
        }

        OnHand += quantity;
        Revalue();
        Applied(now);
    }

    /// <summary>Stock out at the average cost. Returns the unit cost used.</summary>
    /// <param name="allowNegative">Only sales may sell what the system doesn't show (the till never blocks a customer).</param>
    public Money IssueOut(Quantity quantity, bool allowNegative, DateTimeOffset now)
    {
        RequirePositive(quantity);
        if (!allowNegative && quantity > OnHand)
        {
            throw new DomainException($"Only {OnHand.Value:0.####} on hand; can't take out {quantity.Value:0.####}.");
        }

        var cost = AverageCost;
        OnHand -= quantity;
        Revalue();
        Applied(now);
        return cost;
    }

    /// <summary>Takes back stock that came in at <paramref name="unitCost"/> (reversal of a delivery or opening stock).</summary>
    public void RemoveAtCost(Quantity quantity, Money unitCost, DateTimeOffset now)
    {
        RequirePositive(quantity);
        if (quantity > OnHand)
        {
            throw new DomainException($"Only {OnHand.Value:0.####} on hand; the stock from this document was already used.");
        }

        OnHand -= quantity;
        if (OnHand == Quantity.Zero)
        {
            Value = Money.Zero;
        }
        else
        {
            var value = Value.Amount - quantity.Value * unitCost.Amount;
            AverageCost = new Money(Math.Max(0m, value) / OnHand.Value);
            Revalue();
        }

        Applied(now);
    }

    public void SetReorderLevel(Quantity level, DateTimeOffset now)
    {
        if (level < Quantity.Zero)
        {
            throw new DomainException("The reorder level can't be negative.");
        }

        ReorderLevel = level;
        UpdatedAt = Guard.Utc(now, nameof(now));
        RowVersion++;
    }

    /// <summary>
    /// Adds a change another device of the store made (docs/SPRINT-20.md). It already happened, so it is never refused, also when it
    /// takes the stock below zero. The cost rule is the server's (reporting.apply_stock_balance), so every device ends at the same cost.
    /// </summary>
    public void ApplyRemote(StockMovement movement, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(movement);
        if (movement.ProductId != ProductId || movement.BranchId != BranchId || movement.Area != Area)
        {
            throw new DomainException("The movement is for another product, branch or service.");
        }

        AverageCost = AverageAfter(OnHand.Value, AverageCost, movement.QuantityDelta.Value, movement.UnitCost, movement.Type, movement.ReversalOfId is not null);
        OnHand += movement.QuantityDelta;
        Revalue();
        Applied(now);
    }

    /// <summary>The average cost after one change, by the server's rule. Also used to work out what the stock cost on an earlier day.</summary>
    public static Money AverageAfter(decimal onHand, Money average, decimal delta, Money unitCost, StockMovementType type, bool takesBack)
    {
        var after = onHand + delta;
        var newValue = new Money(onHand * average.Amount).Amount + delta * unitCost.Amount;
        if (delta > 0)
        {
            // Stock that comes back from a sale made without a known cost says nothing about the cost.
            if (unitCost > Money.Zero || type is StockMovementType.Opening or StockMovementType.Receipt or StockMovementType.TransferIn
                    or StockMovementType.ConversionIn)
            {
                return onHand <= 0 ? unitCost : new Money(newValue / after);
            }
        }
        else if ((takesBack || type == StockMovementType.TransferIn) && after > 0)
        {
            return new Money(Math.Max(0m, newValue) / after);
        }

        return average;
    }

    /// <summary>The store's cost as the server worked it out from all devices.</summary>
    /// <returns>Whether anything changed.</returns>
    public bool AdoptCost(Money averageCost, DateTimeOffset now)
    {
        if (averageCost == AverageCost || averageCost.IsNegative)
        {
            return false;
        }

        AverageCost = averageCost;
        Revalue();
        UpdatedAt = Guard.Utc(now, nameof(now));
        RowVersion++;
        return true;
    }

    /// <summary>Puts the projection back in line with the ledger; only the store's own check after a download does this.</summary>
    public void Rebuild(Quantity onHand, long movementCount, DateTimeOffset now)
    {
        OnHand = onHand;
        MovementCount = movementCount;
        Revalue();
        UpdatedAt = Guard.Utc(now, nameof(now));
        RowVersion++;
    }

    /// <summary>
    /// A known change turned out to be of another service (docs/SPRINT-39.md): it leaves this balance, or joins it, without a new movement.
    /// The cost follows from the server.
    /// </summary>
    public void Shift(Quantity delta, bool joins, DateTimeOffset now) =>
        Rebuild(joins ? OnHand + delta : OnHand - delta, MovementCount + (joins ? 1 : -1), now);

    private void Revalue() => Value = new Money(OnHand.Value * AverageCost.Amount);

    private void Applied(DateTimeOffset now)
    {
        MovementCount++;
        UpdatedAt = Guard.Utc(now, nameof(now));
        RowVersion++;
    }

    private static void RequirePositive(Quantity quantity)
    {
        if (quantity <= Quantity.Zero)
        {
            throw new DomainException("The quantity must be more than zero.");
        }
    }
}

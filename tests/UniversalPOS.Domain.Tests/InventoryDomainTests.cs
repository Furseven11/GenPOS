using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Domain.Tests;

public sealed class InventoryDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 1, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Branch = Guid.CreateVersion7();
    private static readonly Guid ProductId = Guid.CreateVersion7();
    private static readonly Guid Unit = Guid.CreateVersion7();

    private static StockBalance NewBalance() => new(Guid.CreateVersion7(), Tenant, Branch, ProductId, BusinessArea.Store, Now);

    private static Quantity Q(decimal v) => new(v);

    private static Money M(decimal v) => new(v);

    [Fact]
    public void Deliveries_at_different_costs_give_the_weighted_average()
    {
        var b = NewBalance();
        b.ReceiveIn(Q(10), M(40), Now);   // 10 × 40 = 400
        b.ReceiveIn(Q(30), M(44), Now);   // 30 × 44 = 1320 → 1720 / 40 = 43

        b.OnHand.ShouldBe(Q(40));
        b.AverageCost.ShouldBe(M(43));
        b.Value.ShouldBe(M(1720));
        b.MovementCount.ShouldBe(2);
    }

    [Fact]
    public void Stock_out_uses_the_average_cost_and_cannot_go_negative_unless_selling()
    {
        var b = NewBalance();
        b.ReceiveIn(Q(5), M(10), Now);

        b.IssueOut(Q(2), allowNegative: false, Now).ShouldBe(M(10));
        b.OnHand.ShouldBe(Q(3));
        Should.Throw<DomainException>(() => b.IssueOut(Q(4), allowNegative: false, Now));
        b.OnHand.ShouldBe(Q(3));

        b.IssueOut(Q(4), allowNegative: true, Now);
        b.OnHand.ShouldBe(Q(-1));
        b.Status.ShouldBe(StockStatus.Out);

        // After selling below zero, the next delivery sets the cost.
        b.ReceiveIn(Q(11), M(12), Now);
        b.OnHand.ShouldBe(Q(10));
        b.AverageCost.ShouldBe(M(12));
    }

    [Fact]
    public void Reversing_a_delivery_takes_its_cost_back_out()
    {
        var b = NewBalance();
        b.ReceiveIn(Q(10), M(40), Now);
        b.ReceiveIn(Q(10), M(50), Now);

        b.RemoveAtCost(Q(10), M(50), Now);

        b.OnHand.ShouldBe(Q(10));
        b.AverageCost.ShouldBe(M(40));
        b.Value.ShouldBe(M(400));
        Should.Throw<DomainException>(() => b.RemoveAtCost(Q(11), M(40), Now));
    }

    [Fact]
    public void Status_follows_the_reorder_level()
    {
        var b = NewBalance();
        b.Status.ShouldBe(StockStatus.Out);
        b.ReceiveIn(Q(8), M(1), Now);
        b.Status.ShouldBe(StockStatus.InStock);
        b.SetReorderLevel(Q(10), Now);
        b.Status.ShouldBe(StockStatus.Low);
        Should.Throw<DomainException>(() => b.SetReorderLevel(Q(-1), Now));
    }

    [Fact]
    public void Movements_must_change_stock_and_have_a_non_negative_cost()
    {
        Should.Throw<DomainException>(() => new StockMovement(Guid.CreateVersion7(), Tenant, Branch, Guid.CreateVersion7(), Guid.CreateVersion7(),
            ProductId, BusinessArea.Store, StockMovementType.Receipt, Quantity.Zero, Unit, Quantity.Zero, M(1), null, null, null, Now));
        var m = new StockMovement(Guid.CreateVersion7(), Tenant, Branch, Guid.CreateVersion7(), Guid.CreateVersion7(), ProductId,
            BusinessArea.Store, StockMovementType.AdjustmentOut, Q(-2), Unit, Q(2), M(7.5m), null, AdjustmentReason.Damage, null, Now);
        m.CostAmount.ShouldBe(M(-15));
    }

    [Fact]
    public void Conversion_needs_one_product_out_and_a_different_one_in()
    {
        var doc = new StockDocument(Guid.CreateVersion7(), Tenant, Branch, Guid.CreateVersion7(), StockDocumentType.Conversion, Now,
            Guid.CreateVersion7());
        doc.ReplaceLines([new StockDocumentLine(ProductId, Unit, Q(1), Q(1), Money.Zero, StockLineDirection.Out)], Now);
        Should.Throw<DomainException>(doc.Validate);

        doc.ReplaceLines(
        [
            new StockDocumentLine(ProductId, Unit, Q(1), Q(1), Money.Zero, StockLineDirection.Out),
            new StockDocumentLine(ProductId, Unit, Q(25), Q(25), Money.Zero, StockLineDirection.In),
        ], Now);
        Should.Throw<DomainException>(doc.Validate);

        doc.ReplaceLines(
        [
            new StockDocumentLine(ProductId, Unit, Q(1), Q(1), Money.Zero, StockLineDirection.Out),
            new StockDocumentLine(Guid.CreateVersion7(), Unit, Q(25), Q(25), Money.Zero, StockLineDirection.In),
        ], Now);
        doc.Validate();
    }

    [Fact]
    public void Posted_documents_are_read_only_and_counts_cannot_be_reversed()
    {
        var doc = new StockDocument(Guid.CreateVersion7(), Tenant, Branch, Guid.CreateVersion7(), StockDocumentType.Adjustment, Now,
            Guid.CreateVersion7());
        doc.ReplaceLines([new StockDocumentLine(ProductId, Unit, Q(1), Q(1), Money.Zero, StockLineDirection.Out)], Now);
        Should.Throw<DomainException>(() => doc.MarkPosted("ADJ-1", Now, Guid.CreateVersion7(), null)); // no reason
        doc.SetHeader(null, null, AdjustmentReason.Spoilage, null, Now);
        doc.MarkPosted("ADJ-1", Now, Guid.CreateVersion7(), null);

        Should.Throw<DomainException>(() => doc.SetHeader(null, null, AdjustmentReason.Damage, null, Now));
        Should.Throw<DomainException>(() => doc.ReplaceLines([], Now));
        doc.MarkReversed(Now);
        doc.Status.ShouldBe(StockDocumentStatus.Reversed);

        var count = new StockDocument(Guid.CreateVersion7(), Tenant, Branch, Guid.CreateVersion7(), StockDocumentType.Count, Now,
            Guid.CreateVersion7());
        count.ReplaceLines([new StockDocumentLine(ProductId, Unit, Q(0), Q(0), Money.Zero, StockLineDirection.In, Q(5))], Now);
        Should.Throw<DomainException>(count.Validate); // nothing counted
        count.SetCounted(ProductId, Q(4), Now);
        count.MarkPosted("CNT-1", Now, Guid.CreateVersion7(), null);
        Should.Throw<DomainException>(() => count.MarkReversed(Now));
    }

    [Fact]
    public void Line_cost_per_base_unit_divides_the_pack_cost()
    {
        // 2 SACK of 25 KG at 1,250 per sack = 50 KG at 50 per KG.
        var line = new StockDocumentLine(ProductId, Unit, Q(2), Q(50), M(1250), StockLineDirection.In);
        line.UnitCostPerBase.ShouldBe(M(50));
    }
}

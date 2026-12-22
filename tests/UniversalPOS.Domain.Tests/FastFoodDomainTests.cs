using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Domain.Tests;

/// <summary>Sprint 12: ready list steps, menu board and meal rules, recipes.</summary>
public sealed class FastFoodDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 4, 0, 0, TimeSpan.Zero);
    private static readonly Guid User = Guid.CreateVersion7();

    private static OpenOrder Order(string? name = null) => OpenOrder.PaidFirst(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
        Guid.CreateVersion7(), User, 27, "A27", name, OrderType.TakeOut, "{}", Guid.CreateVersion7(), 10, Now);

    [Fact]
    public void A_fast_order_is_paid_from_the_start_and_moves_to_ready_and_claimed()
    {
        var o = Order("Ana");
        o.Label.ShouldBe("A27 Ana");
        o.Status.ShouldBe(OpenOrderStatus.Paid);
        o.KitchenStatus.ShouldBe(KitchenStatus.Preparing);
        o.MarkReady(User, Now.AddMinutes(4));
        Should.Throw<DomainException>(() => o.MarkReady(User, Now.AddMinutes(5)));
        o.MarkClaimed(User, Now.AddMinutes(6));
        o.ReadyAt.ShouldBe(Now.AddMinutes(4));
        o.UndoKitchen(User, Now.AddMinutes(7));
        o.KitchenStatus.ShouldBe(KitchenStatus.Ready);
        o.ClaimedAt.ShouldBeNull();
        o.UndoKitchen(User, Now.AddMinutes(7));
        o.ReadyAt.ShouldBeNull();
        Should.Throw<DomainException>(() => o.UndoKitchen(User, Now.AddMinutes(7)));
    }

    [Fact]
    public void An_order_is_late_while_it_waits_too_long_and_stays_late_in_the_report()
    {
        var o = Order();
        o.IsLate(Now.AddMinutes(10)).ShouldBeFalse();
        o.IsLate(Now.AddMinutes(11)).ShouldBeTrue();
        o.MarkClaimed(User, Now.AddMinutes(12)); // straight from Preparing: it was ready then
        o.ReadyAt.ShouldBe(Now.AddMinutes(12));
        o.IsLate(Now.AddHours(5)).ShouldBeTrue();
    }

    [Fact]
    public void A_voided_order_stops_unless_it_was_handed_over()
    {
        var o = Order();
        o.StopKitchen(User, Now).ShouldBeTrue();
        o.IsLate(Now.AddHours(1)).ShouldBeFalse();
        Should.Throw<DomainException>(() => o.UndoKitchen(User, Now));
        var claimed = Order();
        claimed.MarkClaimed(User, Now);
        claimed.StopKitchen(User, Now).ShouldBeFalse();
    }

    [Fact]
    public void Board_and_meals_are_checked()
    {
        var item = Guid.CreateVersion7();
        var unit = Guid.CreateVersion7();
        var part = new MealPart(Guid.CreateVersion7(), "Drink", [new MealChoice(item, unit, 25, unit, 35)]);
        var meal = new MealOffer(Guid.CreateVersion7(), "Burger meal", [item], [], [part]);
        new FastFoodSettings([new FastCategory(Guid.CreateVersion7(), "Burgers", [item])], [meal]).Validate();
        meal.HasLarge.ShouldBeTrue();
        meal.NameFor(true).ShouldBe("Burger meal (Large)");

        Should.Throw<DomainException>(() => new FastFoodSettings([new FastCategory(Guid.CreateVersion7(), "Burgers", [item, item])]).Validate());
        Should.Throw<DomainException>(() => new FastFoodSettings([new FastCategory(Guid.CreateVersion7(), "A", []), new FastCategory(Guid.CreateVersion7(), "a", [])]).Validate());
        Should.Throw<DomainException>(() => (meal with { Parts = [] }).Validate());
        Should.Throw<DomainException>(() => (meal with { ProductIds = [] }).Validate());
        Should.Throw<DomainException>(() => (meal with { Parts = [part with { Choices = [new MealChoice(item, unit, 25, unit)] }] }).Validate());
        Should.Throw<DomainException>(() => new FastFoodSettings(LateMinutes: 0).Validate());
    }

    [Fact]
    public void A_recipe_refuses_itself_doubles_and_zero_amounts()
    {
        var (item, unit, bun) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        Recipe Make(params RecipeLine[] lines) => new(Guid.CreateVersion7(), Guid.CreateVersion7(), item, unit, lines, User, Now);
        Make(new RecipeLine(bun, unit, 1, 1)).Lines.Single().ProductId.ShouldBe(bun);
        Make().Lines.ShouldBeEmpty();
        Should.Throw<DomainException>(() => Make(new RecipeLine(item, unit, 1, 1)));
        Should.Throw<DomainException>(() => Make(new RecipeLine(bun, unit, 1, 1), new RecipeLine(bun, unit, 2, 2)));
        Should.Throw<DomainException>(() => Make(new RecipeLine(bun, unit, 0, 0)));
    }
}

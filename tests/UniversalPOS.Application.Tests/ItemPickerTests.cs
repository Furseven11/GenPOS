using UniversalPOS.Application.Common;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Sales;

namespace UniversalPOS.Application.Tests;

/// <summary>The choices panel (docs/SPRINT-12.md §3): any order, few taps, and the same choices when an item is opened again.</summary>
public sealed class ItemPickerTests
{
    private static readonly Guid Burger = Guid.NewGuid(), Order = Guid.NewGuid(), Regular = Guid.NewGuid(), Large = Guid.NewGuid();
    private static readonly Guid Fries = Guid.NewGuid(), Salad = Guid.NewGuid(), Cola = Guid.NewGuid(), Latte = Guid.NewGuid(), Cheese = Guid.NewGuid();
    private static readonly Guid MealId = Guid.NewGuid(), Side = Guid.NewGuid(), Drink = Guid.NewGuid(), Changes = Guid.NewGuid();

    private static ItemPicker Panel(bool sizes = false, bool friesSoldOut = false) => new(new ItemChoicesView(Burger, "Cheeseburger", Order, 89,
        sizes ? [new(Regular, "Regular", 89), new(Large, "Large", 109)] : [],
        [
            new MealView(MealId, "Meal", 60, 85,
            [
                new MealPartView(Side, "Side", [new(Fries, "Fries", Order, 35, Large, "Fries (Large)", 50, friesSoldOut), new(Salad, "Salad", Order, 50, Order, "Salad", 50, false)]),
                new MealPartView(Drink, "Drink", [new(Cola, "Cola", Order, 25, Large, "Cola (Large)", 35, false), new(Latte, "Iced latte", Order, 70, Order, "Iced latte", 70, false)]),
            ]),
        ],
        [new AddOnGroupView(Changes, "Changes", 0, 2, [new("No onion", null, null, 0, false), new("No pickles", null, null, 0, false), new("Cheese", Cheese, Order, 15, false)])]));

    private static void Tap(ItemPicker p, string section, string option)
    {
        var s = p.Sections.First(x => x.Name == section);
        p.Toggle(s, s.Options.First(o => o.Name == option));
    }

    [Fact]
    public void A_meal_with_one_change_needs_two_taps_on_the_panel_and_starts_with_the_first_side_and_drink()
    {
        var p = Panel();
        Tap(p, "Changes", "No onion");
        Tap(p, "Make it a meal", "Meal");

        p.Missing.ShouldBeNull();
        p.Total.ShouldBe(149);
        var lines = p.Build(3);
        lines.Select(l => (l.ProductId, l.AddOnOf, l.AddOnGroupId)).ShouldBe([(Burger, null, null), (Fries, 3, Side), (Cola, 3, Drink)]);
        (lines[0].Note, lines[0].MealId, lines[0].MealLarge).ShouldBe(("No onion", MealId, false));
        p.Parts[0].Options.Select(o => o.Price).ShouldBe([0m, 15m]); // "included", "+15"
    }

    [Fact]
    public void Upsizing_keeps_the_picked_drink_and_a_size_must_be_picked()
    {
        var p = Panel(sizes: true);
        p.Missing.ShouldBe("Pick the size of the Cheeseburger.");
        Should.Throw<ValidationException>(() => p.Build(0));
        Tap(p, "Make it a meal", "Meal");
        Tap(p, "Drink", "Iced latte");
        Tap(p, "Make it a meal", "Meal (Large)");
        Tap(p, "Size", "Large");
        p.SetQuantity(2);

        p.Total.ShouldBe(2 * (109 + 50 + 70));
        p.Build(0).Select(l => (l.ProductId, l.UnitId, l.Quantity)).ShouldBe([(Burger, Large, 2m), (Fries, Large, 2m), (Latte, Order, 2m)]);
        Tap(p, "Make it a meal", "Item only");
        p.Parts.ShouldBeEmpty();
        p.Build(0).Count.ShouldBe(1);
    }

    [Fact]
    public void A_sold_out_side_is_skipped_and_the_limits_of_a_group_hold()
    {
        var p = Panel(friesSoldOut: true);
        Tap(p, "Make it a meal", "Meal");
        p.Parts[0].Picked.Single().Name.ShouldBe("Salad");
        Should.Throw<ValidationException>(() => Tap(p, "Side", "Fries"));
        Tap(p, "Changes", "No onion");
        Tap(p, "Changes", "Cheese");
        Should.Throw<ValidationException>(() => Tap(p, "Changes", "No pickles")).Message.ShouldBe("Changes: pick at most 2.");
        Tap(p, "Changes", "Cheese");
        p.Groups[0].Picked.Count.ShouldBe(1);
    }

    [Fact]
    public void Opening_an_item_again_shows_its_choices_and_changing_it_leaves_the_other_items_alone()
    {
        var cart = new List<CartLineInput>();
        var first = Panel();
        Tap(first, "Make it a meal", "Meal");
        Tap(first, "Changes", "No pickles");
        first.Note = "para kay Ana";
        first.Apply(cart);
        var second = Panel();
        Tap(second, "Changes", "Cheese");
        second.Apply(cart);
        cart[0] = cart[0] with { Discount = 5, Picks = [new UniversalPOS.Domain.Sales.SpecialPick(0, 1)] };

        var again = Panel();
        again.Load(cart, 0);
        again.Note.ShouldBe("para kay Ana");
        again.Groups[0].Picked.Single().Name.ShouldBe("No pickles");
        again.Parts.Select(x => x.Picked.Single().Name).ShouldBe(["Fries", "Cola"]);
        again.Build(0).Select(l => l with { Discount = 0, Picks = null }).ShouldBe(cart.Take(3).Select(l => l with { Discount = 0, Picks = null }));

        again.Apply(cart, 0);
        cart.Take(3).ShouldAllBe(l => l.Picks!.Single().Quantity == 1); // the SC/PWD tick covers the whole meal
        Tap(again, "Make it a meal", "Item only");
        again.Apply(cart, 0).ShouldBe(0);
        cart.Select(l => (l.ProductId, l.AddOnOf)).ShouldBe([(Burger, null), (Burger, null), (Cheese, 1)]);
        (cart[0].Discount, cart[0].MealId).ShouldBe((5m, null));
    }
}

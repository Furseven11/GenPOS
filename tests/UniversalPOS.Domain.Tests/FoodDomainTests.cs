using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Domain.Tests;

/// <summary>Sprint 08e: food settings, add-on lines and order type on a sale.</summary>
public sealed class FoodDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 1, 0, 0, TimeSpan.Zero);
    private static readonly Guid Adobo = Guid.CreateVersion7();
    private static readonly Guid Rice = Guid.CreateVersion7();

    private static SaleLineDraft Line(string name, decimal price, int? parent = null, string? note = null) =>
        new(Guid.CreateVersion7(), "SKU", name, Guid.CreateVersion7(), "ORDER", new Quantity(1), new Quantity(1), new Money(price), new Money(price),
            LinePriceSource.Retail, Money.Zero, Guid.CreateVersion7(), TaxKind.Vat, 0.12m, false, Money.Zero, Note: note, ParentLineNumber: parent);

    private static Sale NewSale(IReadOnlyList<SaleLineDraft> lines, OrderType type = OrderType.DineIn) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), "SAL-1-000001",
            PriceMode.Auto, null, lines, Money.Zero, [new TenderDraft("CASH", "Cash", true, new Money(500), null)], Now, null,
            extras: new SaleExtras(null, OrderType: type));

    private static AddOnGroup Group(int min = 0, int max = 1, params AddOnOption[] options) =>
        new(Guid.CreateVersion7(), "Rice", min, max, options.Length == 0 ? [new("Plain rice", Rice)] : options, [Adobo], []);

    [Fact]
    public void A_sale_keeps_the_order_type_notes_and_add_on_parents()
    {
        var sale = NewSale([Line("Adobo", 60, note: "walang sibuyas"), Line("Plain rice", 15, parent: 1)], OrderType.TakeOut);

        sale.OrderType.ShouldBe(OrderType.TakeOut);
        sale.Lines[0].Note.ShouldBe("walang sibuyas");
        sale.Lines[1].ParentLineNumber.ShouldBe(1);
        sale.Total.Amount.ShouldBe(75m);
    }

    [Fact]
    public void An_add_on_must_follow_an_ordinary_item()
    {
        Should.Throw<DomainException>(() => NewSale([Line("Plain rice", 15, parent: 1), Line("Adobo", 60)]));
        Should.Throw<DomainException>(() => NewSale([Line("Adobo", 60), Line("Rice", 15, parent: 1), Line("Egg", 10, parent: 2)]));
        Should.Throw<DomainException>(() => NewSale([Line("Adobo", 60, note: new string('x', 101))]));
    }

    [Fact]
    public void Add_on_groups_apply_to_their_items_and_categories()
    {
        var category = Guid.CreateVersion7();
        var group = new AddOnGroup(Guid.CreateVersion7(), "Rice", 0, 1, [new("Plain rice", Rice)], [Adobo], [category]);

        group.AppliesTo(Adobo, []).ShouldBeTrue();
        group.AppliesTo(Guid.CreateVersion7(), [category]).ShouldBeTrue();
        group.AppliesTo(Guid.CreateVersion7(), [Guid.CreateVersion7()]).ShouldBeFalse();
    }

    [Fact]
    public void Food_settings_reject_bad_groups()
    {
        new FoodSettings(true, OrderType.DineIn, null, [Group()]).Validate();
        Should.Throw<DomainException>(() => new FoodSettings(true, OrderType.Delivery, null, []).Validate());
        Should.Throw<DomainException>(() => Group(min: 2, max: 1).Validate());
        Should.Throw<DomainException>(() => Group(max: 2).Validate()); // more picks than choices
        Should.Throw<DomainException>(() => Group(0, 1, new AddOnOption("Spicy", null, 5m)).Validate()); // a priced note
        Should.Throw<DomainException>(() => Group(0, 2, new AddOnOption("Rice", Rice), new AddOnOption("rice", Rice)).Validate());
        Should.Throw<DomainException>(() => new AddOnGroup(Guid.CreateVersion7(), "Rice", 0, 1, [new("Plain rice", Rice)], [], []).Validate());
    }

    [Fact]
    public void Menu_availability_is_switched_on_and_off()
    {
        var row = new MenuAvailability(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Adobo, false, Now, null);

        row.Available.ShouldBeFalse();
        row.Set(true, Now.AddHours(1), Guid.CreateVersion7());
        row.Available.ShouldBeTrue();
        row.RowVersion.ShouldBe(2);
    }

    private static OpenOrder NewOrder(string? name = "Juan") =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), 7, name,
            OrderType.DineIn, 2, "{}", Now);

    [Fact]
    public void An_open_order_is_labelled_by_number_and_name_and_closes_once()
    {
        var order = NewOrder();
        order.Label.ShouldBe("#7 Juan");
        NewOrder(null).Label.ShouldBe("#7");
        order.IsOpen.ShouldBeTrue();

        var sale = Guid.CreateVersion7();
        order.MarkPaid(sale, Guid.CreateVersion7(), Now.AddMinutes(30));

        order.Status.ShouldBe(OpenOrderStatus.Paid);
        order.SaleId.ShouldBe(sale);
        Should.Throw<DomainException>(() => order.Cancel("Left", Guid.CreateVersion7(), Now.AddHours(1)));
        Should.Throw<DomainException>(() => order.SetLines("{}", Guid.CreateVersion7(), Now.AddHours(1)));
    }

    [Fact]
    public void An_open_order_needs_an_order_type_sensible_guests_and_a_short_name()
    {
        var order = NewOrder();
        Should.Throw<DomainException>(() => order.Update("Juan", OrderType.None, 2, "{}", Guid.CreateVersion7(), Now));
        Should.Throw<DomainException>(() => order.Update("Juan", OrderType.DineIn, -1, "{}", Guid.CreateVersion7(), Now));
        Should.Throw<DomainException>(() => order.Update(new string('x', OpenOrder.NameMaxLength + 1), OrderType.DineIn, 1, "{}", Guid.CreateVersion7(), Now));
    }

    [Fact]
    public void A_cancel_ticket_needs_a_reason_and_an_order_ticket_keeps_none()
    {
        KitchenTicket Ticket(KitchenTicketKind kind, string? reason) => new(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), 1, kind, null, "Kitchen", "[]", reason, null, Now);

        Should.Throw<DomainException>(() => Ticket(KitchenTicketKind.Cancel, null));
        Ticket(KitchenTicketKind.Cancel, "Wrong order").Reason.ShouldBe("Wrong order");
        Ticket(KitchenTicketKind.Order, "ignored").Reason.ShouldBeNull();
    }

    [Fact]
    public void Kitchen_stations_need_their_own_names()
    {
        var dupes = FoodSettings.Default with
        {
            Stations = [new KitchenStation(Guid.CreateVersion7(), "Bar", []), new KitchenStation(Guid.CreateVersion7(), "bar ", [])],
        };
        Should.Throw<DomainException>(dupes.Validate);
        (FoodSettings.Default with { Stations = [new KitchenStation(Guid.CreateVersion7(), "Grill", [])] }).Validate();
    }
}

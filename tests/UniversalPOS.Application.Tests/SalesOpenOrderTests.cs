using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Tests;

/// <summary>Sprint 08e Step 2: open orders by number/name, kitchen tickets per station, cancel with approval, move/merge, pay.</summary>
public sealed class SalesOpenOrderTests : IDisposable
{
    private const string OwnerPin = "135790";
    private const string ManagerPin = "246801";
    private const string CashierPin = "975310";

    private readonly TestApp _app = new();

    private FakeStore Store => _app.Store;
    private OpenOrderHandler Orders => _app.Get<OpenOrderHandler>();
    private CheckoutHandler Checkout => _app.Get<CheckoutHandler>();
    private FoodHandler Food => _app.Get<FoodHandler>();

    public void Dispose() => _app.Dispose();

    private Guid Unit(string code) => Store.Units.Single(u => u.Code == code).Id;

    private Guid Tax(string code) => Store.TaxCategories.Single(t => t.Code == code).Id;

    private sealed record Menu(Guid Adobo, Guid Rice, Guid IcedTea, AddOnGroup RiceGroup, Guid Ulam, Guid Drinks);

    private async Task<Menu> SetUpAsync(bool kitchenTickets = true, bool stations = true)
    {
        var business = await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        await _app.Get<SignInHandler>().SignInWithPinAsync("owner", OwnerPin);
        var users = _app.Get<UserManagementHandler>();
        await users.CreateAsync(new CreateUserCommand("mara", "Mara Manager", ManagerPin, null,
            [business.BranchId], [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Manager).Id, business.BranchId)]));
        await users.CreateAsync(new CreateUserCommand("carl", "Carl Cashier", CashierPin, null,
            [business.BranchId], [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Cashier).Id, null)]));
        var setup = _app.Get<CatalogSetupHandler>();
        var ulam = await setup.SaveCategoryAsync(new SaveCategoryCommand(null, "Ulam", null));
        var drinks = await setup.SaveCategoryAsync(new SaveCategoryCommand(null, "Drinks", null));
        var products = _app.Get<ProductManagementHandler>();
        Task<Guid> Menu(string sku, string name, decimal price, Guid category) =>
            products.CreateAsync(new CreateProductCommand(sku, name, null, ProductType.Menu, Unit("ORDER"), Tax(DefaultTaxCategories.Vat), category,
                null, false, null, price));
        var adobo = await Menu("ADOBO", "Pork adobo", 60m, ulam);
        var rice = await Menu("RICE", "Plain rice", 15m, ulam);
        var tea = await Menu("TEA", "Iced tea", 25m, drinks);
        var riceGroup = new AddOnGroup(Guid.CreateVersion7(), "Rice", 0, 1, [new("Plain rice", rice)], [adobo], []);
        IReadOnlyList<KitchenStation>? list = stations
            ? [new KitchenStation(Guid.CreateVersion7(), "Kitchen", [ulam]), new KitchenStation(Guid.CreateVersion7(), "Bar", [drinks])]
            : null;
        await Food.SaveSettingsAsync(new SaveFoodSettingsCommand(new FoodSettings(true, OrderType.DineIn, null, [riceGroup], kitchenTickets, list)));
        return new Menu(adobo, rice, tea, riceGroup, ulam, drinks);
    }

    private CartInput Cart(params CartLineInput[] lines) => new(PriceMode.Auto, lines, OrderType: OrderType.DineIn);

    /// <summary>2 adobo with 2 rice, 1 iced tea.</summary>
    private CartLineInput[] FirstRound(Menu m) =>
    [
        new(m.Adobo, Unit("ORDER"), 2, Note: "walang sibuyas"),
        new(m.Rice, Unit("ORDER"), 2, AddOnOf: 0, AddOnGroupId: m.RiceGroup.Id),
        new(m.IcedTea, Unit("ORDER"), 1),
    ];

    private static string Text(ReceiptDocument d) => string.Join("\n", ReceiptBuilder.ToText(d));

    [Fact]
    public async Task An_order_opens_by_number_and_name_keeps_its_items_and_numbers_count_up()
    {
        var m = await SetUpAsync();
        await _app.Get<SignInHandler>().SignInWithPinAsync("carl", CashierPin);

        var first = await Orders.SaveAsync(new SaveOpenOrderCommand(null, "Juan", OrderType.DineIn, 3, Cart(FirstRound(m))));
        var second = await Orders.SaveAsync(new SaveOpenOrderCommand(null, null, OrderType.TakeOut, 0, Cart(new CartLineInput(m.Adobo, Unit("ORDER"), 1))));

        first.Label.ShouldBe("#1 Juan");
        second.Label.ShouldBe("#2");
        first.Cart.Lines.Count.ShouldBe(3);
        first.Cart.Lines.ShouldAllBe(l => l.OrderLineId != null && l.SentAt == null);
        first.Cart.Lines[1].AddOnOf.ShouldBe(0);
        first.UnsentCount.ShouldBe(3);
        var rows = await Orders.ListAsync();
        rows.Select(r => r.Label).ShouldBe(["#1 Juan", "#2"]);
        rows[0].Total.ShouldBe(175m); // 2 × 60 + 2 × 15 + 25
        rows[0].ItemCount.ShouldBe(2);
        rows[0].GuestCount.ShouldBe(3);
        Store.Outbox.ShouldContain(o => o.EventType == OpenOrderEvents.Saved);
        Store.Sales.ShouldBeEmpty(); // an open order is not a sale and uses no number

        // Add an item later: the till sends the whole cart back with the line ids.
        var more = first.Cart.Lines.Append(new CartLineInput(m.IcedTea, Unit("ORDER"), 1)).ToArray();
        var saved = await Orders.SaveAsync(new SaveOpenOrderCommand(first.Id, "Juan", OrderType.DineIn, 3, Cart(more), first.Version));
        saved.Cart.Lines.Count.ShouldBe(4);
        saved.Cart.Lines.Take(3).Select(l => l.OrderLineId).ShouldBe(first.Cart.Lines.Select(l => l.OrderLineId));

        // A stale copy is refused.
        await Should.ThrowAsync<ValidationException>(() => Orders.SaveAsync(new SaveOpenOrderCommand(first.Id, "Juan", OrderType.DineIn, 3,
            Cart(FirstRound(m)), first.Version)));
    }

    [Fact]
    public async Task Send_to_kitchen_prints_only_new_items_per_station_and_locks_them()
    {
        var m = await SetUpAsync();
        await _app.Get<SignInHandler>().SignInWithPinAsync("carl", CashierPin);
        var order = await Orders.SaveAsync(new SaveOpenOrderCommand(null, "Juan", OrderType.DineIn, 2, Cart(FirstRound(m))));

        var sent = await Orders.SendToKitchenAsync(order.Id, PaperWidth.Mm80);

        sent.Tickets.Select(t => t.StationName).ShouldBe(["Kitchen", "Bar"], ignoreOrder: true);
        var kitchen = Text(sent.Tickets.Single(t => t.StationName == "Kitchen").Document);
        kitchen.ShouldContain("ORDER #1 Juan");
        kitchen.ShouldContain("2 x Pork adobo");
        kitchen.ShouldContain("+ Plain rice");
        kitchen.ShouldContain("* walang sibuyas");
        kitchen.ShouldContain("DINE-IN");
        kitchen.ShouldContain(KitchenTicketBuilder.Footer);
        kitchen.ShouldContain("NOT VALID FOR CLAIM");
        kitchen.ShouldNotContain("Iced tea");
        Text(sent.Tickets.Single(t => t.StationName == "Bar").Document).ShouldContain("1 x Iced tea");
        Store.KitchenTickets.Count.ShouldBe(2);
        Store.KitchenTickets.ShouldAllBe(t => t.Number == 1 && t.Kind == KitchenTicketKind.Order);
        sent.Order!.UnsentCount.ShouldBe(0);
        sent.Order.Cart.Lines.ShouldAllBe(l => l.SentAt != null);

        // Nothing new: nothing to send. Then one more tea goes alone, as ticket 2.
        await Should.ThrowAsync<ValidationException>(() => Orders.SendToKitchenAsync(order.Id, PaperWidth.Mm80));
        var withTea = await Orders.SaveAsync(new SaveOpenOrderCommand(order.Id, "Juan", OrderType.DineIn, 2,
            Cart([.. sent.Order.Cart.Lines, new CartLineInput(m.IcedTea, Unit("ORDER"), 1)]), sent.Order.Version));
        var again = await Orders.SendToKitchenAsync(withTea.Id, PaperWidth.Mm80);
        again.Tickets.Single().StationName.ShouldBe("Bar");
        Store.KitchenTickets.Last().Number.ShouldBe(2);

        // A sent item can't be changed or dropped through the cart.
        var lines = again.Order!.Cart.Lines.ToList();
        var changed = lines.Select((l, i) => i == 0 ? l with { Quantity = 1 } : l).ToArray();
        (await Should.ThrowAsync<ValidationException>(() => Orders.SaveAsync(new SaveOpenOrderCommand(order.Id, "Juan", OrderType.DineIn, 2,
            Cart(changed), again.Order.Version)))).Message.ShouldContain("sent to the kitchen");
        (await Should.ThrowAsync<ValidationException>(() => Orders.SaveAsync(new SaveOpenOrderCommand(order.Id, "Juan", OrderType.DineIn, 2,
            Cart([.. lines.Skip(3)]), again.Order.Version)))).Message.ShouldContain("sent to the kitchen");

        // Its price and discount may still change (e.g. a discount at bill-out).
        var discounted = lines.Select((l, i) => i == 2 ? l with { Discount = 5 } : l).ToArray();
        (await Orders.SaveAsync(new SaveOpenOrderCommand(order.Id, "Juan", OrderType.DineIn, 2, Cart(discounted), again.Order.Version)))
            .Cart.Lines[2].Discount.ShouldBe(5);
    }

    [Fact]
    public async Task With_no_stations_all_items_go_to_one_Kitchen_ticket_and_with_tickets_off_nothing_is_sent()
    {
        var m = await SetUpAsync(kitchenTickets: true, stations: false);
        var order = await Orders.SaveAsync(new SaveOpenOrderCommand(null, null, OrderType.DineIn, 0, Cart(FirstRound(m))));

        var sent = await Orders.SendToKitchenAsync(order.Id, PaperWidth.Mm58);

        sent.Tickets.Single().StationName.ShouldBe("Kitchen");
        Text(sent.Tickets[0].Document).ShouldContain("Iced tea");

        var food = await Food.GetSettingsAsync();
        await Food.SaveSettingsAsync(new SaveFoodSettingsCommand(food with { KitchenTickets = false }));
        var other = await Orders.SaveAsync(new SaveOpenOrderCommand(null, null, OrderType.DineIn, 0, Cart(FirstRound(m))));
        (await Should.ThrowAsync<ValidationException>(() => Orders.SendToKitchenAsync(other.Id, PaperWidth.Mm80))).Message.ShouldContain("off");
    }

    [Fact]
    public async Task Cancelling_a_sent_item_needs_a_manager_and_prints_a_cancel_ticket()
    {
        var m = await SetUpAsync();
        await _app.Get<SignInHandler>().SignInWithPinAsync("carl", CashierPin);
        var order = await Orders.SaveAsync(new SaveOpenOrderCommand(null, "Juan", OrderType.DineIn, 2, Cart(FirstRound(m))));
        var sent = await Orders.SendToKitchenAsync(order.Id, PaperWidth.Mm80);
        var adobo = sent.Order!.Cart.Lines[0].OrderLineId!.Value;
        var command = new CancelOrderLineCommand(order.Id, adobo, 1, "Customer changed mind");

        (await Should.ThrowAsync<ApprovalRequiredException>(() => Orders.CancelLineAsync(command, PaperWidth.Mm80)))
            .Permission.ShouldBe(Permissions.FoodCancelSent);
        await Should.ThrowAsync<ValidationException>(() => Orders.CancelLineAsync(command with { Reason = " " }, PaperWidth.Mm80));
        var grant = await _app.Get<ApprovalService>().ApproveAsync(Permissions.FoodCancelSent, "mara", ManagerPin);
        var result = await Orders.CancelLineAsync(command with { ApprovalId = grant.Id }, PaperWidth.Mm80);

        var ticket = Text(result.Tickets.Single().Document);
        ticket.ShouldContain(KitchenTicketBuilder.CancelTitle);
        ticket.ShouldContain("1 x Pork adobo");
        ticket.ShouldContain("+ Plain rice");
        ticket.ShouldContain("Reason: Customer changed mind");
        ticket.ShouldContain("Approved by: Mara Manager");
        result.Order!.Cart.Lines[0].Quantity.ShouldBe(1); // 2 - 1
        result.Order.Cart.Lines[1].Quantity.ShouldBe(1);  // rice follows
        var row = Store.KitchenTickets.Last();
        row.Kind.ShouldBe(KitchenTicketKind.Cancel);
        row.ApprovedBy.ShouldBe(Store.Users.Single(u => u.Username == "mara").Id);
        Store.Audit.ShouldContain(a => a.Action == "food.order.item_cancelled");
    }

    [Fact]
    public async Task Unsent_items_are_removed_freely_and_an_order_without_sent_items_is_cancelled_without_a_manager()
    {
        var m = await SetUpAsync();
        await _app.Get<SignInHandler>().SignInWithPinAsync("carl", CashierPin);
        var order = await Orders.SaveAsync(new SaveOpenOrderCommand(null, null, OrderType.DineIn, 0, Cart(FirstRound(m))));

        var fewer = await Orders.SaveAsync(new SaveOpenOrderCommand(order.Id, null, OrderType.DineIn, 0, Cart(order.Cart.Lines[2]), order.Version));
        fewer.Cart.Lines.Single().ProductId.ShouldBe(m.IcedTea);

        var result = await Orders.CancelOrderAsync(new CancelOpenOrderCommand(order.Id, "Left"), PaperWidth.Mm80);
        result.Tickets.ShouldBeEmpty();
        Store.OpenOrders.Single().Status.ShouldBe(OpenOrderStatus.Cancelled);
        (await Orders.ListAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Paying_an_order_makes_one_sale_and_closes_the_order_in_the_same_step()
    {
        var m = await SetUpAsync();
        await _app.Get<SignInHandler>().SignInWithPinAsync("carl", CashierPin);
        var order = await Orders.SaveAsync(new SaveOpenOrderCommand(null, "Juan", OrderType.DineIn, 2, Cart(FirstRound(m))));
        var sent = await Orders.SendToKitchenAsync(order.Id, PaperWidth.Mm80);

        // An add-on paid without its item is refused; so are order lines without the order.
        var cart = sent.Order!.Cart;
        await Should.ThrowAsync<ValidationException>(() => Checkout.CompleteAsync(new CompleteSaleCommand(cart with { Lines = [cart.Lines[1] with { AddOnOf = null }] },
            [new TenderInput("CASH", 200m)], OpenOrderId: order.Id)));
        await Should.ThrowAsync<ValidationException>(() => Checkout.CompleteAsync(new CompleteSaleCommand(cart, [new TenderInput("CASH", 200m)])));

        // The adobo runs out after it was ordered: the order can still be paid.
        await Food.SetAvailabilityAsync(new SetMenuAvailabilityCommand([m.Adobo], false));
        var result = await Checkout.CompleteAsync(new CompleteSaleCommand(cart, [new TenderInput("CASH", 200m)], OpenOrderId: order.Id));

        result.Total.ShouldBe(175m);
        var sale = Store.Sales.Single();
        sale.OrderType.ShouldBe(OrderType.DineIn);
        sale.Lines.Count.ShouldBe(3);
        sale.Lines[1].ParentLineNumber.ShouldBe(1);
        var closed = Store.OpenOrders.Single();
        closed.Status.ShouldBe(OpenOrderStatus.Paid);
        closed.SaleId.ShouldBe(sale.Id);
        Store.Outbox.ShouldContain(o => o.EventType == OpenOrderEvents.Closed);
        await Should.ThrowAsync<ValidationException>(() => Checkout.CompleteAsync(new CompleteSaleCommand(cart, [new TenderInput("CASH", 200m)],
            OpenOrderId: order.Id)));
    }

    [Fact]
    public async Task Items_move_to_another_order_and_orders_merge()
    {
        var m = await SetUpAsync();
        var a = await Orders.SaveAsync(new SaveOpenOrderCommand(null, "Juan", OrderType.DineIn, 2, Cart(FirstRound(m))));
        var b = await Orders.SaveAsync(new SaveOpenOrderCommand(null, "Maria", OrderType.DineIn, 1, Cart(new CartLineInput(m.IcedTea, Unit("ORDER"), 1))));
        await Orders.SendToKitchenAsync(a.Id, PaperWidth.Mm80);
        var adobo = (await Orders.GetAsync(a.Id)).Cart.Lines[0].OrderLineId!.Value;

        var left = await Orders.MoveLineAsync(new MoveOrderLineCommand(a.Id, adobo, b.Id));

        left.Cart.Lines.Single().ProductId.ShouldBe(m.IcedTea);
        var maria = await Orders.GetAsync(b.Id);
        maria.Cart.Lines.Select(l => l.ProductId).ShouldBe([m.IcedTea, m.Adobo, m.Rice]);
        maria.Cart.Lines[2].AddOnOf.ShouldBe(1);
        maria.Cart.Lines[1].SentAt.ShouldNotBeNull(); // still sent

        var merged = await Orders.MergeAsync(new MergeOrdersCommand(a.Id, b.Id));
        merged.Cart.Lines.Count.ShouldBe(4);
        merged.GuestCount.ShouldBe(3);
        Store.OpenOrders.Single(o => o.Id == a.Id).Status.ShouldBe(OpenOrderStatus.Merged);
        (await Orders.ListAsync()).Single().Label.ShouldBe("#2 Maria");

        // Moving to a new order opens #3.
        var tea = merged.Cart.Lines[0].OrderLineId!.Value;
        await Orders.MoveLineAsync(new MoveOrderLineCommand(b.Id, tea, null, "Pedro"));
        (await Orders.ListAsync()).Select(r => r.Label).ShouldBe(["#2 Maria", "#3 Pedro"]);
    }

    [Fact]
    public async Task Orders_need_food_service_on()
    {
        await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        await _app.Get<SignInHandler>().SignInWithPinAsync("owner", OwnerPin);

        await Should.ThrowAsync<ValidationException>(() => Orders.SaveAsync(new SaveOpenOrderCommand(null, null, OrderType.DineIn, 0, CartInput.Empty)));
    }
}

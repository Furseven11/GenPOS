using System.Text.Json;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Sales;
using UniversalPOS.Application.StoreOrders;
using UniversalPOS.Contracts.StoreOrders;
using UniversalPOS.Domain.StoreOrders;

namespace UniversalPOS.Application.Tests;

/// <summary>Sprint 48: a customer's QR order at the counter, from the list of items to the paid sale, and what a customer may not do.</summary>
public sealed partial class SalesTests
{
    private const string Ana = "11111111111111111111111111111111";
    private const string Ben = "22222222222222222222222222222222";
    private const int ThreePm = 15 * 60;

    private IStoreOrderCounter Customer => _app.Get<IStoreOrderCounter>();
    private StoreOrderDesk Desk => _app.Get<StoreOrderDesk>();

    private Guid DeviceId => Guid.Parse(Store.Settings[AppSettingKeys.CurrentDeviceId]!);

    private void TakesOrders(int maxWaiting = 15, IReadOnlyList<StoreHoldDto>? held = null, Guid? counter = null) => Store.Settings[AppSettingKeys.StoreOrders] =
        JsonSerializer.Serialize(new StoreOrderTillState(new StoreOrderRulesDto(counter ?? DeviceId, 7 * 60, 20 * 60, 60, 30, maxWaiting), held ?? []), JsonSerializerOptions.Web);

    private StoreCartLine Want(Guid product, string unit, int quantity) => new($"{product:N}.{Unit(unit):N}", quantity);

    private static StoreOrderRequest Order(decimal total, params StoreCartLine[] lines) => new(Guid.CreateVersion7(), "Ana", null, ThreePm, total, lines);

    private async Task<Guid> SendAsync(StoreOrderRequest order, string phone = Ana)
    {
        var (_, link) = await Customer.SubmitAsync(order, "Door", phone);
        return Store.StoreOrders.Single(o => o.Link == link).Id;
    }

    private static async Task RefusedAsync(StoreOrderRefusal reason, Func<Task> work) => (await Should.ThrowAsync<StoreOrderRefusedException>(work)).Reason.ShouldBe(reason);

    [Fact]
    public async Task Customers_see_items_with_prices_and_sold_out_but_never_how_many_are_left()
    {
        await SetUpAsync();
        var (rice, coke) = (await RiceAsync(), await CokeAsync());
        TakesOrders();
        await SignIn.LockAsync(); // nobody has to be at the counter

        var menu = await Customer.MenuAsync();

        menu.Items.Select(i => (i.Name, i.Price, i.SoldOut)).ShouldBe([("Coke 1.5L", 112m, false), ("Sinandomeng (Kilogram)", 50m, false), ("Sinandomeng (Sack)", 1200m, false)], ignoreOrder: true);
        JsonSerializer.Serialize(menu).ShouldNotContain("500");

        var check = await Customer.CheckAsync(new StoreCart([Want(rice, "SACK", 10), Want(coke, "PC", 11), Want(Guid.NewGuid(), "PC", 1)]));
        check.Lines.Select(l => (l.State, l.Amount)).ShouldBe([("ok", 11_500m), ("few", 0m), ("gone", 0m)]); // the till's own price for ten sacks
        check.Total.ShouldBe(11_500m);
    }

    [Fact]
    public async Task Accepting_holds_the_pieces_and_paying_ends_the_order_with_the_sale()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        TakesOrders();
        var id = await SendAsync(Order(1008, Want(coke, "PC", 9)));
        (await Customer.CheckAsync(new StoreCart([Want(coke, "PC", 9)]))).Lines[0].State.ShouldBe("ok"); // nothing is held before the staff says yes
        OnHand(coke).ShouldBe(10);

        await Desk.AcceptAsync(id);

        (await Customer.CheckAsync(new StoreCart([Want(coke, "PC", 2)]))).Lines[0].State.ShouldBe("few");
        (await Till.ListTilesAsync(null, null)).Single(t => t.ProductId == coke).OnHandText.ShouldBe("10 PC · 9 held");
        (await Till.PriceAsync(Cart(new CartLineInput(coke, Unit("PC"), 2)))).Lines[0].StockWarning.ShouldNotBeNull().ShouldContain("9 reserved");
        (await Desk.ForServerAsync()).Holds.ShouldHaveSingleItem().Quantity.ShouldBe(9);

        var (cart, title, total) = await Desk.OpenInCartAsync(id);
        (title, total).ShouldBe(("Order Q1 · Ana", 1008m));
        cart.CustomerName.ShouldBeNull();
        (await Till.PriceAsync(cart)).Lines[0].StockWarning.ShouldBeNull(); // its own pieces
        await Checkout.CompleteAsync(new CompleteSaleCommand(cart, [Cash(1100)]));

        OnHand(coke).ShouldBe(1);
        var order = Store.StoreOrders.Single();
        (order.Status, order.SaleId).ShouldBe((StoreOrderStatus.Paid, Store.Sales.Single().Id));
        Store.Sales.Single().CustomerName.ShouldBeNull();
        (await Desk.ForServerAsync()).Holds.ShouldBeEmpty();
        await RefusedAsync(StoreOrderRefusal.Done, () => Customer.StatusAsync(order.Link, Ana));
        (await Should.ThrowAsync<ValidationException>(() => Checkout.CompleteAsync(new CompleteSaleCommand(cart, [Cash(1100)])))).Message.ShouldContain("already paid");
    }

    [Fact]
    public async Task Another_counter_sees_what_is_held_as_the_server_tells_it()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        TakesOrders(held: [new StoreHoldDto(Guid.NewGuid(), coke, "Store", 3, _app.Clock.UtcNow.AddHours(1)), new StoreHoldDto(Guid.NewGuid(), coke, "Store", 5, _app.Clock.UtcNow)],
            counter: Guid.NewGuid());

        (await Till.ListTilesAsync(null, null)).Single().OnHandText.ShouldBe("10 PC · 3 held"); // the second hold is over
        (await Desk.IsCounterAsync()).ShouldBeFalse();
        await RefusedAsync(StoreOrderRefusal.Closed, () => Customer.MenuAsync());
    }

    [Fact]
    public async Task The_order_page_shows_no_name_and_only_the_sender_can_cancel_an_accepted_order()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        TakesOrders();
        var order = Order(112, Want(coke, "PC", 1)) with { Name = "  Ana\u202E\u0007 Reyes ", Mobile = "0917 555 0101" };
        var (code, link) = await Customer.SubmitAsync(order, "Door", Ana);
        (await Customer.SubmitAsync(order, "Door", Ana)).ShouldBe((code, link)); // tapped twice
        await RefusedAsync(StoreOrderRefusal.Invalid, () => Customer.SubmitAsync(order, "Door", Ben));
        var saved = Store.StoreOrders.ShouldHaveSingleItem();
        saved.Name.ShouldBe("Ana Reyes");

        var seen = await Customer.StatusAsync(link, Ben);
        (seen.State, seen.CanCancel, seen.PickUpAt).ShouldBe(("sent", true, ThreePm));
        JsonSerializer.Serialize(seen).ShouldNotContain("Reyes");
        JsonSerializer.Serialize(seen).ShouldNotContain("555");

        await Desk.AcceptAsync(saved.Id);
        (await Customer.StatusAsync(link, Ben)).CanCancel.ShouldBeFalse();
        await RefusedAsync(StoreOrderRefusal.Invalid, () => Customer.CancelAsync(link, Ben));
        await RefusedAsync(StoreOrderRefusal.Invalid, () => Customer.CancelAsync(link, string.Empty));
        (await Customer.StatusAsync(link, Ana)).HeldUntil.ShouldBe(ThreePm + 60);
        await Customer.CancelAsync(link, Ana);
        (await Customer.StatusAsync(link, Ana)).State.ShouldBe("cancelled");
        await RefusedAsync(StoreOrderRefusal.Gone, () => Customer.StatusAsync(OrderLinkCode.New(), Ana));
    }

    [Fact]
    public async Task Too_many_wrong_or_late_orders_are_refused()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        TakesOrders(maxWaiting: 3);
        var one = Want(coke, "PC", 1);
        await RefusedAsync(StoreOrderRefusal.Changed, () => SendAsync(Order(1, one)));
        await RefusedAsync(StoreOrderRefusal.Invalid, () => SendAsync(Order(112, one) with { PickUpAt = 9 * 60 })); // now it is 9:00
        await RefusedAsync(StoreOrderRefusal.Invalid, () => SendAsync(Order(112, one) with { Name = "\u202E " }));
        await RefusedAsync(StoreOrderRefusal.Invalid, () => SendAsync(Order(112, one) with { Mobile = "call me" }));
        await RefusedAsync(StoreOrderRefusal.Invalid, () => SendAsync(Order(112, Want(coke, "PC", -1))));
        await RefusedAsync(StoreOrderRefusal.Invalid, () => SendAsync(Order(112, one, one)));
        await SendAsync(Order(112, one));
        await SendAsync(Order(112, one));
        await RefusedAsync(StoreOrderRefusal.Mine, () => SendAsync(Order(112, one)));
        await SendAsync(Order(112, one), Ben);
        await RefusedAsync(StoreOrderRefusal.Busy, () => SendAsync(Order(112, one), Ben));
        await Desk.SetPausedAsync(true);
        await RefusedAsync(StoreOrderRefusal.Closed, () => Customer.MenuAsync());
        await Desk.SetPausedAsync(false);
        (await Customer.MenuAsync()).Items.ShouldNotBeEmpty();
        _app.Clock.UtcNow = _app.Clock.UtcNow.AddHours(12); // 9 PM
        await RefusedAsync(StoreOrderRefusal.Closed, () => Customer.MenuAsync());
    }

    [Fact]
    public async Task Late_orders_end_by_themselves_and_the_customer_is_forgotten_well_within_a_day()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        TakesOrders();
        var held = await SendAsync(Order(112, Want(coke, "PC", 1)));
        await Desk.AcceptAsync(held);
        var unanswered = await SendAsync(Order(112, Want(coke, "PC", 1)), Ben);
        _app.Clock.UtcNow = _app.Clock.UtcNow.AddMinutes(31);
        await Should.ThrowAsync<ValidationException>(() => Desk.AcceptAsync(unanswered));
        await Desk.TidyAsync();
        StoreOrder Of(Guid id) => Store.StoreOrders.Single(o => o.Id == id);
        (Of(unanswered).Status, Of(held).Status).ShouldBe((StoreOrderStatus.Expired, StoreOrderStatus.Held));
        _app.Clock.UtcNow = _app.Clock.UtcNow.AddHours(7); // 4:31 PM, one hour after the pick-up time is over
        await Desk.TidyAsync();
        Of(held).Status.ShouldBe(StoreOrderStatus.NotCollected);
        (Of(unanswered).Name, Of(unanswered).Phone, Of(held).Name).ShouldBe((null, string.Empty, "Ana"));
        (await Desk.FinishedTodayAsync()).Count.ShouldBe(2);
        _app.Clock.UtcNow = _app.Clock.UtcNow.AddHours(2);
        await Desk.TidyAsync();
        Of(held).Name.ShouldBeNull();
    }

    [Fact]
    public async Task The_customer_learns_which_item_is_not_available()
    {
        await SetUpAsync();
        var (rice, coke) = (await RiceAsync(), await CokeAsync());
        TakesOrders();
        var id = await SendAsync(Order(162, Want(coke, "PC", 1), Want(rice, "KG", 1)));
        var shown = await Desk.GetAsync(id);
        shown.Lines.Select(l => l.Stock).ShouldBe(["10 PC left", "500 KG left"]);
        shown.HoldUntil.ShouldBe("4:00 PM");

        await Desk.RefuseAsync(id, [0]);

        var view = await Customer.StatusAsync(Store.StoreOrders.Single().Link, Ana);
        view.State.ShouldBe("notAvailable");
        view.Items.Select(i => i.Available).ShouldBe([false, true]);
        await Should.ThrowAsync<ValidationException>(() => Desk.AcceptAsync(id));
    }
}

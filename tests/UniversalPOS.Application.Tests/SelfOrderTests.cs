using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Food.SelfOrdering;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Licensing;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Tests;

/// <summary>Sprint 19 Step 1: kiosk orders from the menu to the paid sale, and what a kiosk may not do.</summary>
public sealed class SelfOrderTests : IDisposable
{
    private readonly TestApp _app = new();
    private Guid _burger;
    private Guid _fries;
    private Guid _coke;
    private Guid _hidden;
    private PairedKiosk _kiosk = null!;

    private FakeStore Store => _app.Store;
    private SelfOrderHandler Customer => _app.Get<SelfOrderHandler>();
    private SelfOrderDesk Desk => _app.Get<SelfOrderDesk>();

    public void Dispose() => _app.Dispose();

    private Guid Unit(string code) => Store.Units.Single(u => u.Code == code).Id;

    private Task<Guid> ItemAsync(string sku, string name, decimal? price, Guid category) =>
        _app.Get<ProductManagementHandler>().CreateAsync(new CreateProductCommand(sku, name, null, ProductType.Menu, Unit("ORDER"),
            Store.TaxCategories.Single(t => t.Code == DefaultTaxCategories.Vat).Id, category, null, false, null, price));

    /// <summary>Burger ₱99 in two sizes and as a meal, with "No onion" and extra fries ₱20; fries ₱45; Coke ₱40; one item off the board.</summary>
    private async Task SetUpAsync(bool pair = true)
    {
        await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        await _app.Get<SignInHandler>().SignInWithPinAsync("owner", "135790");
        var food = await _app.Get<CatalogSetupHandler>().SaveCategoryAsync(new SaveCategoryCommand(null, "Burgers", null));
        _burger = await ItemAsync("BURGER", "Cheeseburger", 99, food);
        _fries = await ItemAsync("FRIES", "Fries", 45, food);
        _coke = await ItemAsync("COKE", "Coke", 40, food);
        _hidden = await ItemAsync("STAFF", "Staff meal", 1, food);
        await _app.Get<FoodHandler>().SaveSettingsAsync(new SaveFoodSettingsCommand(FoodSettings.Default with
        {
            AddOnGroups = [new AddOnGroup(Guid.CreateVersion7(), "Changes", 0, 2, [new("No onion"), new("More fries", _fries, 20)], [_burger], [])],
        }));
        await _app.Get<StoreModulesHandler>().SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(true, false, true, false)));
        await _app.Get<FastFoodHandler>().SaveSizesAsync(new SaveSizesCommand(_burger, [new("Regular", 99), new("Double", 149)]));
        var order = Unit("ORDER");
        await _app.Get<FastFoodHandler>().SaveSettingsAsync(new SaveFastFoodCommand(FastFoodSettings.Default with
        {
            Board = [new FastCategory(Guid.CreateVersion7(), "Best sellers", [_burger, _fries, _coke])],
            Meals =
            [
                new MealOffer(Guid.CreateVersion7(), "Burger meal", [_burger], [],
                [
                    new MealPart(Guid.CreateVersion7(), "Side", [new MealChoice(_fries, order, 35)]),
                    new MealPart(Guid.CreateVersion7(), "Drink", [new MealChoice(_coke, order, 25)]),
                ]),
            ],
        }));
        if (pair)
        {
            await Desk.SetEnabledAsync(true);
            var code = await Desk.NewPairingCodeAsync();
            var paired = await Customer.PairAsync(code.Code, "Door kiosk");
            _kiosk = (await Customer.FindKioskAsync(paired.Key))!;
        }
    }

    private static SelfOrderRequest Order(decimal total, params SelfOrderLine[] lines) => new(Guid.CreateVersion7(), "TakeOut", "Ana", total, lines);

    private static SelfOrderLine Line(Guid item, int quantity = 1, params (string Section, string Option)[] picks) =>
        new(item, quantity, picks.Select(p => new SelfOrderPick(p.Section, p.Option)).ToList());

    /// <summary>Picks by the names on the screen, the way the page does with the keys of the menu.</summary>
    private async Task<SelfOrderLine> BurgerAsync(int quantity, string size, bool meal, params string[] changes)
    {
        var item = (await Customer.MenuAsync()).Categories.Single().Items.Single(i => i.Id == _burger);
        (string, string) Key(string kind, string name)
        {
            var s = item.Sections.Single(x => x.Kind == kind);
            return (s.Key, s.Options.Single(o => o.Name == name).Key);
        }

        return Line(_burger, quantity, [Key("size", size), .. meal ? new[] { Key("meal", "Burger meal") } : [], .. changes.Select(c => Key("extras", c))]);
    }

    [Fact]
    public async Task The_menu_shows_what_the_board_shows_with_every_choice_and_its_price()
    {
        await SetUpAsync();
        await _app.Get<FoodHandler>().SetAvailabilityAsync(new SetMenuAvailabilityCommand([_coke], false));
        await _app.Get<SignInHandler>().SignOutAsync(); // nobody is signed in

        var menu = await Customer.MenuAsync();

        var items = menu.Categories.ShouldHaveSingleItem().Items;
        items.Select(i => (i.Name, i.Price, i.SoldOut)).ShouldBe([("Cheeseburger", 99m, false), ("Fries", 45m, false), ("Coke", 40m, true)]);
        var burger = items[0].Sections;
        burger.Select(s => s.Kind).ShouldBe(["size", "extras"]); // no meal: its only drink is sold out
        burger[0].Options.Select(o => (o.Name, o.Amount)).ShouldBe([("Regular", 99m), ("Double", 149m)]);
        burger[1].Options.Select(o => (o.Name, o.Price, o.Amount)).ShouldBe([("No onion", null, 0m), ("More fries", (decimal?)20m, 20m)]);

        await _app.Get<SignInHandler>().SignInWithPinAsync("owner", "135790");
        await _app.Get<FoodHandler>().SetAvailabilityAsync(new SetMenuAvailabilityCommand([_coke], true));
        var meal = (await Customer.MenuAsync()).Categories[0].Items[0].Sections.Single(s => s.Kind == "meal");
        meal.Options.Select(o => (o.Name, o.Price, o.Amount)).ShouldBe([("Item only", null, 0m), ("Burger meal", (decimal?)60m, 0m)]);
        meal.Options[0].Sections.ShouldBeEmpty();
        meal.Options[1].Sections.Select(s => (s.Name, s.Options.Single().Amount)).ShouldBe([("Side", 35m), ("Drink", 25m)]);
    }

    [Fact]
    public async Task A_kiosk_order_waits_opens_in_the_cart_and_leaves_the_list_when_it_is_paid()
    {
        await SetUpAsync();
        await _app.Get<SignInHandler>().LockAsync(); // the till's screen is locked
        var changed = 0;
        _app.Get<SelfOrderSignal>().OrdersChanged += (_, _) => changed++;

        var burger = await BurgerAsync(2, "Double", meal: true, "No onion", "More fries");
        var request = Order(0, burger, Line(_coke));
        var total = await Customer.PriceAsync(request);
        total.ShouldBe((2 * (149 + 35 + 25 + 20)) + 40);
        var got = await Customer.SubmitAsync(_kiosk, request with { Total = total });

        got.ShouldBe(new SelfOrderReceived("Q1", total));
        changed.ShouldBe(1);
        Store.Sales.ShouldBeEmpty(); // a request only: no sale, no order number, no stock
        Store.OpenOrders.ShouldBeEmpty();

        await _app.Get<SignInHandler>().SignInWithPinAsync("owner", "135790");
        var row = (await Desk.WaitingAsync()).ShouldHaveSingleItem();
        (row.Code, row.Name, row.OrderType, row.SourceName, row.ItemCount, row.Total).ShouldBe(("Q1", "Ana", OrderType.TakeOut, "Door kiosk", 3, total));

        var cart = await Desk.OpenAsync(row.Id);
        (cart.FastFood, cart.OrderType, cart.CustomerName, cart.Lines.Count).ShouldBe((true, OrderType.TakeOut, "Ana", 5));
        cart.Lines[0].Note.ShouldBe("No onion");
        (await Desk.WaitingAsync()).Count.ShouldBe(1); // still there: clearing the cart loses nothing

        // Held and taken back: it still knows which order it is.
        var held = await _app.Get<CheckoutHandler>().HoldAsync(new HoldCartCommand(cart));
        cart = await _app.Get<CheckoutHandler>().ResumeAsync(held);
        var paid = await _app.Get<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(cart, [new TenderInput("CASH", 1000)]));

        paid.Total.ShouldBe(total);
        paid.OrderCode.ShouldBe("A1");
        (await Desk.WaitingAsync()).ShouldBeEmpty();
        var order = Store.SelfOrders.Single();
        (order.Status, order.SaleId).ShouldBe((SelfOrderStatus.Paid, paid.SaleId));

        // A second cart of the same order can't be paid again.
        var again = await Should.ThrowAsync<ValidationException>(() =>
            _app.Get<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(cart, [new TenderInput("CASH", 1000)])));
        again.Message.ShouldContain("already paid");
        Store.Sales.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Sending_the_same_order_again_gives_the_same_number()
    {
        await SetUpAsync();
        var request = Order(45, Line(_fries));
        (await Customer.SubmitAsync(_kiosk, request)).Code.ShouldBe("Q1");
        await _app.Get<FoodHandler>().SetAvailabilityAsync(new SetMenuAvailabilityCommand([_fries], false));
        (await Customer.SubmitAsync(_kiosk, request)).Code.ShouldBe("Q1");
        Store.SelfOrders.Count.ShouldBe(1);

        (await Customer.SubmitAsync(_kiosk, Order(40, Line(_coke)))).Code.ShouldBe("Q2");
        _app.Clock.UtcNow = _app.Clock.UtcNow.AddDays(1);
        (await Customer.SubmitAsync(_kiosk, Order(40, Line(_coke)))).Code.ShouldBe("Q1"); // a new day
    }

    [Fact]
    public async Task What_the_customer_did_not_see_is_never_charged()
    {
        await SetUpAsync();
        async Task ChangedAsync(SelfOrderRequest r) =>
            (await Should.ThrowAsync<SelfOrderRefusedException>(() => Customer.SubmitAsync(_kiosk, r))).Reason.ShouldBe(SelfOrderRefusal.Changed);

        await ChangedAsync(Order(44, Line(_fries))); // another total
        await ChangedAsync(Order(1, Line(_hidden))); // not on the board
        await ChangedAsync(Order(99, Line(_burger))); // no size
        await ChangedAsync(Order(45, Line(_fries, 1, ("extras:x", "text:Free")))); // a choice that does not exist
        var twice = await BurgerAsync(1, "Regular", false, "No onion", "No onion");
        await ChangedAsync(Order(99, twice));
        await _app.Get<FoodHandler>().SetAvailabilityAsync(new SetMenuAvailabilityCommand([_fries], false));
        await ChangedAsync(Order(45, Line(_fries)));

        await Should.ThrowAsync<ValidationException>(() => Customer.SubmitAsync(_kiosk, Order(0)));
        await Should.ThrowAsync<ValidationException>(() => Customer.SubmitAsync(_kiosk, Order(40 * 21, Line(_coke, 21))));
        await Should.ThrowAsync<ValidationException>(() => Customer.SubmitAsync(_kiosk, Order(-40, Line(_coke, -1))));
        await Should.ThrowAsync<ValidationException>(() => Customer.SubmitAsync(_kiosk, Order(40, Line(_coke)) with { OrderType = "Delivery" }));
        Store.SelfOrders.ShouldBeEmpty();
    }

    [Fact]
    public async Task Unpaid_orders_leave_the_list_and_old_ones_are_deleted()
    {
        await SetUpAsync();
        await Customer.SubmitAsync(_kiosk, Order(40, Line(_coke)));
        var row = (await Desk.WaitingAsync()).Single();
        var cart = await Desk.OpenAsync(row.Id);
        _app.Clock.UtcNow = _app.Clock.UtcNow.AddMinutes(31);
        (await Desk.WaitingAsync()).ShouldBeEmpty();
        await Customer.SubmitAsync(_kiosk, Order(45, Line(_fries)));
        Store.SelfOrders[0].Status.ShouldBe(SelfOrderStatus.Expired);

        // It ran out while the customer was already paying: that is still fine.
        await _app.Get<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(cart, [new TenderInput("CASH", 100)]));
        Store.SelfOrders[0].Status.ShouldBe(SelfOrderStatus.Paid);

        var fries = (await Desk.WaitingAsync()).Single();
        await Desk.RemoveAsync(fries.Id);
        (await Desk.WaitingAsync()).ShouldBeEmpty();
        await Should.ThrowAsync<ValidationException>(() => Desk.RemoveAsync(fries.Id));
        await Should.ThrowAsync<ValidationException>(() => Desk.OpenAsync(fries.Id));

        _app.Clock.UtcNow = _app.Clock.UtcNow.AddDays(31);
        await Customer.SubmitAsync(_kiosk, Order(40, Line(_coke)));
        Store.SelfOrders.ShouldHaveSingleItem().Status.ShouldBe(SelfOrderStatus.Waiting);
    }

    [Fact]
    public async Task Only_so_many_orders_can_wait()
    {
        await SetUpAsync();
        for (var i = 0; i < SelfOrderHandler.MaxWaiting; i++)
        {
            await Customer.SubmitAsync(_kiosk, Order(40, Line(_coke)));
        }

        (await Should.ThrowAsync<SelfOrderRefusedException>(() => Customer.SubmitAsync(_kiosk, Order(40, Line(_coke))))).Reason.ShouldBe(SelfOrderRefusal.Busy);
    }

    [Fact]
    public async Task Nothing_is_answered_while_self_ordering_or_the_module_is_off()
    {
        await SetUpAsync(pair: false);
        (await Customer.IsOnAsync()).ShouldBeFalse();
        async Task ClosedAsync() => (await Should.ThrowAsync<SelfOrderRefusedException>(() => Customer.MenuAsync())).Reason.ShouldBe(SelfOrderRefusal.Closed);
        await ClosedAsync();
        await Should.ThrowAsync<ValidationException>(() => Desk.NewPairingCodeAsync());

        await Desk.SetEnabledAsync(true);
        (await Customer.IsOnAsync()).ShouldBeTrue();
        await Customer.MenuAsync();

        await _app.Get<StoreModulesHandler>().SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(true, false, false, false)));
        (await Customer.IsOnAsync()).ShouldBeFalse();
        await ClosedAsync();
    }

    [Fact]
    public async Task A_pairing_code_works_once_for_ten_minutes_and_five_tries()
    {
        await SetUpAsync(pair: false);
        await Desk.SetEnabledAsync(true);
        Task<PairKioskResult> Pair(string code) => Customer.PairAsync(code, "Kiosk");
        await Should.ThrowAsync<ValidationException>(() => Pair("123456")); // no code was made

        var code = (await Desk.NewPairingCodeAsync()).Code;
        var paired = await Pair(code);
        await Should.ThrowAsync<ValidationException>(() => Pair(code));
        var settings = await Desk.GetSettingsAsync();
        settings.Kiosks.ShouldHaveSingleItem().KeyHash.ShouldNotContain(paired.Key);
        (await Customer.FindKioskAsync(paired.Key))!.Name.ShouldBe("Kiosk");
        (await Customer.FindKioskAsync(paired.Key + "0")).ShouldBeNull();
        (await Customer.FindKioskAsync(null)).ShouldBeNull();

        code = (await Desk.NewPairingCodeAsync()).Code;
        var wrong = code == "000000" ? "000001" : "000000";
        for (var i = 0; i < KioskPairing.MaxTries; i++)
        {
            await Should.ThrowAsync<ValidationException>(() => Pair(wrong));
        }

        await Should.ThrowAsync<ValidationException>(() => Pair(code)); // right, but tried too often

        code = (await Desk.NewPairingCodeAsync()).Code;
        _app.Clock.UtcNow = _app.Clock.UtcNow.AddMinutes(10);
        await Should.ThrowAsync<ValidationException>(() => Pair(code));

        await Desk.RemoveKioskAsync(settings.Kiosks[0].Id);
        (await Customer.FindKioskAsync(paired.Key)).ShouldBeNull();
        Store.Audit.Select(a => a.Action).ShouldContain("selforder.kiosk.removed");
    }

    [Fact]
    public async Task A_cashier_takes_orders_but_does_not_set_up_kiosks()
    {
        await SetUpAsync();
        var branch = Store.Branches.Single().Id;
        await _app.Get<UserManagementHandler>().CreateAsync(new CreateUserCommand("carl", "Carl Cashier", "975310", null, [branch],
            [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Cashier).Id, null)]));
        await Customer.SubmitAsync(_kiosk, Order(40, Line(_coke)));
        await _app.Get<SignInHandler>().SignInWithPinAsync("carl", "975310");

        (await Desk.WaitingAsync()).Count.ShouldBe(1);
        await Should.ThrowAsync<Exception>(() => Desk.SetEnabledAsync(false));
        await Should.ThrowAsync<Exception>(() => Desk.NewPairingCodeAsync());
        await Should.ThrowAsync<Exception>(() => Desk.RemoveKioskAsync(_kiosk.Id));
        (await Desk.GetSettingsAsync()).Enabled.ShouldBeTrue();
    }

    [Fact]
    public async Task A_new_device_becomes_a_kiosk_and_leaves_only_with_its_pin()
    {
        var kiosk = _app.Get<KioskSetupHandler>();
        (await kiosk.GetAsync()).ShouldBeNull();
        await Should.ThrowAsync<ValidationException>(() => kiosk.CheckAsync("12345"));
        await kiosk.SaveAsync("192.168.1.20", "KEY", "Door kiosk", "Kape Diem", "246810");
        (await kiosk.GetAsync())!.ExitPinHash.ShouldNotBe("246810");

        await Should.ThrowAsync<ValidationException>(() => kiosk.LeaveAsync("111111"));
        await kiosk.ChangeAddressAsync("246810", "192.168.1.30");
        (await kiosk.GetAsync())!.TillAddress.ShouldBe("192.168.1.30");

        for (var i = 0; i < KioskPinGuard.MaxTries; i++)
        {
            await Should.ThrowAsync<ValidationException>(() => kiosk.LeaveAsync("111111"));
        }

        await Should.ThrowAsync<ValidationException>(() => kiosk.LeaveAsync("246810")); // must wait first
        _app.Clock.UtcNow = _app.Clock.UtcNow.AddMinutes(1);
        await kiosk.LeaveAsync("246810");
        (await kiosk.GetAsync()).ShouldBeNull();
    }

    [Fact]
    public async Task A_device_with_a_store_becomes_a_kiosk_only_for_someone_who_may_set_it_up()
    {
        await SetUpAsync();
        await _app.Get<SignInHandler>().SignOutAsync();
        await Should.ThrowAsync<NotSignedInException>(() => _app.Get<KioskSetupHandler>().CheckAsync("246810"));
        await _app.Get<SignInHandler>().SignInWithPinAsync("owner", "135790");
        await _app.Get<KioskSetupHandler>().CheckAsync("246810");
    }
}

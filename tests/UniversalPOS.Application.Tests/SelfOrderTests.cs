using UniversalPOS.Application.Abstractions.Hardware;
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
            _kiosk = await PairAsync("Door kiosk");
        }
    }

    private async Task<PairedKiosk> PairAsync(string name) =>
        (await Customer.FindKioskAsync((await Customer.PairAsync((await Desk.NewPairingCodeAsync()).Code, name)).KioskId))!;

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

        got.ShouldBe(new SelfOrderReceived("Q1", total, 15));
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

    private async Task BusyAsync(PairedKiosk kiosk) =>
        (await Should.ThrowAsync<SelfOrderRefusedException>(() => Customer.SubmitAsync(kiosk, Order(40, Line(_coke))))).Reason.ShouldBe(SelfOrderRefusal.Busy);

    [Fact]
    public async Task Only_so_many_orders_can_wait()
    {
        await SetUpAsync();
        await Desk.SetUnpaidMinutesAsync(120);
        async Task FillAsync(PairedKiosk kiosk)
        {
            for (var i = 0; i < SelfOrderHandler.MaxWaitingPerKiosk; i++)
            {
                await Customer.SubmitAsync(kiosk, Order(40, Line(_coke)));
                _app.Clock.UtcNow = _app.Clock.UtcNow.AddSeconds(30); // slow enough for the pace
            }

            await BusyAsync(kiosk);
        }

        await FillAsync(_kiosk);
        await FillAsync(await PairAsync("Door kiosk")); // another kiosk still can
        await FillAsync(await PairAsync("Window kiosk"));
        await BusyAsync(await PairAsync("Fourth")); // the list is full
        (await Desk.GetSettingsAsync()).Kiosks.Select(k => k.Name).ShouldBe(["Door kiosk", "Door kiosk 2", "Window kiosk", "Fourth"]);

        // Someone played with the kiosks: the cashier clears the list at once, but not the order that is being paid.
        var open = (await Desk.WaitingAsync())[0].Id;
        (await Desk.RemoveAllAsync(open)).ShouldBe(SelfOrderHandler.MaxWaiting - 1);
        (await Desk.WaitingAsync()).ShouldHaveSingleItem().Id.ShouldBe(open);
        Store.Audit.Count(x => x.Action == "selforder.removed_all").ShouldBe(1);
    }

    [Fact]
    public async Task One_kiosk_cannot_send_order_after_order()
    {
        await SetUpAsync();
        var first = Order(40, Line(_coke));
        await Customer.SubmitAsync(_kiosk, first);
        for (var i = 1; i < SelfOrderPace.MaxOrders; i++)
        {
            await Customer.SubmitAsync(_kiosk, Order(40, Line(_coke)));
            await Customer.SubmitAsync(_kiosk, first); // a repeated send is no new order
        }

        await Desk.RemoveAllAsync(); // an empty list does not open the door again
        await BusyAsync(_kiosk);
        await Customer.SubmitAsync(await PairAsync("Other"), Order(40, Line(_coke)));
        _app.Clock.UtcNow = _app.Clock.UtcNow + SelfOrderPace.Window;
        await Customer.SubmitAsync(_kiosk, Order(40, Line(_coke)));

        var big = await Should.ThrowAsync<ValidationException>(() => Customer.PriceAsync(Order(0, Line(_coke, 20), Line(_fries, 20), Line(_coke, 20), Line(_fries))));
        big.Message.ShouldContain("at most 60 items");
    }

    [Fact]
    public async Task The_cashier_can_pause_the_kiosks_and_the_pause_ends_by_itself()
    {
        await SetUpAsync();
        await Desk.SetPausedAsync(true);
        (await Should.ThrowAsync<SelfOrderRefusedException>(() => Customer.SubmitAsync(_kiosk, Order(40, Line(_coke))))).Reason.ShouldBe(SelfOrderRefusal.Closed);
        (await Customer.IsOpenAsync()).ShouldBeFalse();
        (await Customer.IsOnAsync()).ShouldBeTrue(); // it still answers, to say so
        await Desk.SetPausedAsync(false);
        await Customer.SubmitAsync(_kiosk, Order(40, Line(_coke)));

        await Desk.SetPausedAsync(true);
        _app.Clock.UtcNow = _app.Clock.UtcNow + SelfOrderDesk.PauseTime;
        (await Customer.IsOpenAsync()).ShouldBeTrue();
        Store.Audit.Select(x => x.Action).ShouldContain("selforder.paused");
    }

    [Fact]
    public async Task The_store_chooses_how_long_an_unpaid_order_waits()
    {
        await SetUpAsync();
        await Should.ThrowAsync<ValidationException>(() => Desk.SetUnpaidMinutesAsync(4));
        await Should.ThrowAsync<ValidationException>(() => Desk.SetUnpaidMinutesAsync(121));
        await Desk.SetUnpaidMinutesAsync(10);
        await Customer.SubmitAsync(_kiosk, Order(40, Line(_coke)));
        _app.Clock.UtcNow = _app.Clock.UtcNow.AddMinutes(9);
        (await Desk.WaitingAsync()).Count.ShouldBe(1);
        _app.Clock.UtcNow = _app.Clock.UtcNow.AddMinutes(1);
        (await Desk.WaitingAsync()).ShouldBeEmpty();
        await Customer.SubmitAsync(_kiosk, Order(40, Line(_coke)));
        Store.SelfOrders[0].Status.ShouldBe(SelfOrderStatus.Expired);
    }

    // ---- Step 2: customers' phones ----
    private Task<SelfOrderReceived> PhoneAsync(string phone, string address = "192.168.1.50") =>
        Customer.SubmitFromPhoneAsync(phone, address, Order(40, Line(_coke)));

    [Fact]
    public async Task A_phone_orders_with_the_stores_code_and_has_one_unpaid_order_at_a_time()
    {
        await SetUpAsync(pair: false);
        (await Customer.IsPhoneTokenAsync("")).ShouldBeFalse();
        await Desk.SetPhonesEnabledAsync(true);
        var token = (await Desk.GetSettingsAsync()).Phones!.Token;
        (await Customer.IsOnAsync()).ShouldBeTrue();
        (await Customer.IsPhoneTokenAsync(token)).ShouldBeTrue();
        (await Customer.IsPhoneTokenAsync(token[..^1])).ShouldBeFalse();
        await Should.ThrowAsync<ValidationException>(() => Desk.NewPairingCodeAsync()); // kiosks are still off

        var first = Order(40, Line(_coke));
        (await Customer.SubmitFromPhoneAsync("a", "192.168.1.50", first)).ShouldBe(new SelfOrderReceived("Q1", 40, 15));
        (await Customer.SubmitFromPhoneAsync("a", "192.168.1.50", first)).Code.ShouldBe("Q1");
        (await Should.ThrowAsync<SelfOrderRefusedException>(() => PhoneAsync("a"))).Message.ShouldContain("Q1 is not paid yet");
        (await PhoneAsync("b")).Code.ShouldBe("Q2");
        var row = (await Desk.WaitingAsync())[0];
        row.SourceName.ShouldBe("Phone");

        await _app.Get<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(await Desk.OpenAsync(row.Id), [new TenderInput("CASH", 40)]));
        (await PhoneAsync("a")).Code.ShouldBe("Q3"); // paid, so the next one is welcome
        _app.Clock.UtcNow = _app.Clock.UtcNow.AddMinutes(15);
        (await PhoneAsync("b")).Code.ShouldBe("Q4"); // the old one ran out

        await Desk.NewPhoneCodeAsync();
        (await Customer.IsPhoneTokenAsync(token)).ShouldBeFalse();
        var next = (await Desk.GetSettingsAsync()).Phones!.Token;
        await Desk.SetPhonesEnabledAsync(false);
        (await Customer.IsPhoneTokenAsync(next)).ShouldBeFalse();
        (await Should.ThrowAsync<SelfOrderRefusedException>(() => PhoneAsync("c"))).Reason.ShouldBe(SelfOrderRefusal.Closed);
        await Desk.SetPhonesEnabledAsync(true);
        (await Customer.IsPhoneTokenAsync(next)).ShouldBeTrue(); // the printed code works again
    }

    [Fact]
    public async Task Phones_together_have_limits_and_leave_room_for_the_kiosk()
    {
        await SetUpAsync();
        await Desk.SetPhonesEnabledAsync(true);
        async Task PhoneBusyAsync(string address) =>
            (await Should.ThrowAsync<SelfOrderRefusedException>(() => PhoneAsync(Guid.NewGuid().ToString("N"), address))).Reason.ShouldBe(SelfOrderRefusal.Busy);

        for (var i = 0; i < SelfOrderHandler.MaxWaitingFromPhones; i++)
        {
            await PhoneAsync(Guid.NewGuid().ToString("N"), $"192.168.1.{100 + (i / SelfOrderPace.MaxOrders)}"); // a program that forgets its cookie
            if (i == SelfOrderPace.MaxOrders - 1)
            {
                await PhoneBusyAsync("192.168.1.100"); // one address is stopped
            }
        }

        await PhoneBusyAsync("192.168.1.200"); // all phones are stopped
        await Customer.SubmitAsync(_kiosk, Order(40, Line(_coke))); // the kiosk is not

        await Desk.RemoveAllAsync();
        for (var i = 0; i < SelfOrderPace.MaxPhoneOrders - SelfOrderHandler.MaxWaitingFromPhones; i++)
        {
            await PhoneAsync(Guid.NewGuid().ToString("N"), $"192.168.2.{i}");
        }

        await PhoneBusyAsync("192.168.3.1"); // too many in five minutes, also with an empty list
        await Desk.SetPausedAsync(true);
        (await Should.ThrowAsync<SelfOrderRefusedException>(() => PhoneAsync("x"))).Reason.ShouldBe(SelfOrderRefusal.Closed);
    }

    [Fact]
    public async Task Phones_from_the_internet_have_a_smaller_share_of_the_list()
    {
        await SetUpAsync(pair: false);
        await Desk.SetPhonesEnabledAsync(true);
        await Desk.SetPhonesOnlineAsync(true);
        Task<SelfOrderReceived> FarAsync(int i) => Customer.SubmitFromPhoneAsync(Guid.NewGuid().ToString("N"), $"203.0.113.{i}", Order(40, Line(_coke)), online: true);
        for (var i = 0; i < SelfOrderHandler.MaxWaitingFromInternet; i++)
        {
            await FarAsync(i);
        }

        (await Should.ThrowAsync<SelfOrderRefusedException>(() => FarAsync(99))).Reason.ShouldBe(SelfOrderRefusal.Busy);
        await PhoneAsync("in the store"); // still has room
        (await Desk.WaitingAsync())[0].SourceName.ShouldBe("Phone, internet");
        OrderPoster.ForInternet("S", "https://x/api/m/1/2/").ToHtml(_ => [1]).ShouldNotContain("Wi-Fi");
    }

    [Fact]
    public async Task The_poster_holds_the_menu_and_the_wifi()
    {
        await SetUpAsync(pair: false);
        await Desk.SetPhonesEnabledAsync(true);
        var phones = (await Desk.GetSettingsAsync()).Phones!;
        var plain = OrderPoster.For("Kape <Diem>", "192.168.1.20", 5190, phones);
        plain.MenuLink.ShouldBe($"http://192.168.1.20:5190/m/{phones.Token}/");
        plain.WifiCode.ShouldBeNull();
        plain.ToReceipt(PaperWidth.Mm58).Lines.OfType<ReceiptQrLine>().Select(l => l.Data).ShouldBe([plain.MenuLink]);

        await Should.ThrowAsync<ValidationException>(() => Desk.SavePhoneWifiAsync("Guest", "short"));
        await Desk.SavePhoneWifiAsync("Guest; Kape", "p:a\\ss,word");
        await Desk.RememberPhoneAddressAsync("192.168.1.20");
        phones = (await Desk.GetSettingsAsync()).Phones!;
        phones.Address.ShouldBe("192.168.1.20");
        var poster = OrderPoster.For("Kape <Diem>", "192.168.1.20", 5190, phones);
        poster.WifiCode.ShouldBe("WIFI:T:WPA;S:Guest\\; Kape;P:p\\:a\\\\ss\\,word;;");
        poster.ToReceipt(PaperWidth.Mm80).Lines.OfType<ReceiptQrLine>().Select(l => l.Data).ShouldBe([poster.WifiCode, poster.MenuLink]);
        var html = poster.ToHtml(_ => [1]);
        html.ShouldContain("Kape &lt;Diem&gt;");
        html.ShouldNotContain("<Diem>");
        Store.Audit.ShouldAllBe(a => a.NewValues == null || !a.NewValues.Contains("word"));

        await Desk.SavePhoneWifiAsync("Open", null);
        OrderPoster.For("S", "10.0.0.2", 5190, (await Desk.GetSettingsAsync()).Phones!).WifiCode.ShouldBe("WIFI:T:nopass;S:Open;;");
    }

    [Fact]
    public async Task A_blocked_device_is_shown_and_written_down_once_an_hour()
    {
        await SetUpAsync();
        var shown = 0;
        _app.Get<SelfOrderSignal>().Attacked += (_, _) => shown++;
        await Customer.ReportAttackAsync("192.168.1.66");
        await Customer.ReportAttackAsync("192.168.1.66");
        shown.ShouldBe(2);
        _app.Get<SelfOrderSignal>().LastAttack!.Address.ShouldBe("192.168.1.66");
        Store.Audit.Count(x => x.Action == "selforder.blocked").ShouldBe(1);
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
    public async Task A_pairing_code_works_once_for_ten_minutes()
    {
        await SetUpAsync(pair: false);
        await Desk.SetEnabledAsync(true);
        Task<PairKioskResult> Pair(string code) => Customer.PairAsync(code, "Kiosk");
        await Should.ThrowAsync<ValidationException>(() => Pair("2345-6789-ABCD")); // no code was made
        await Should.ThrowAsync<ValidationException>(() => Pair(""));

        var code = (await Desk.NewPairingCodeAsync()).Code;
        code.ShouldMatch("^[2-9A-Z]{4}-[2-9A-Z]{4}-[2-9A-Z]{4}$");
        await Should.ThrowAsync<ValidationException>(() => Pair("2345-6789-ABCD"));
        var paired = await Pair(code.Replace("-", " ", StringComparison.Ordinal).ToLowerInvariant()); // typed another way
        await Should.ThrowAsync<ValidationException>(() => Pair(code));
        (await Customer.FindKioskAsync(paired.KioskId))!.Key.ShouldBe(paired.Key);
        paired.Key.Length.ShouldBe(64);
        (await Customer.FindKioskAsync(Guid.NewGuid())).ShouldBeNull();
        Store.Audit.ShouldAllBe(a => a.NewValues == null || !a.NewValues.Contains(paired.Key));

        code = (await Desk.NewPairingCodeAsync()).Code;
        var newer = (await Desk.NewPairingCodeAsync()).Code;
        await Should.ThrowAsync<ValidationException>(() => Pair(code)); // replaced
        _app.Clock.UtcNow = _app.Clock.UtcNow.AddMinutes(10);
        await Should.ThrowAsync<ValidationException>(() => Pair(newer));

        await Desk.RemoveKioskAsync(paired.KioskId);
        (await Customer.FindKioskAsync(paired.KioskId)).ShouldBeNull();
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
        await Desk.SetPausedAsync(true); // against someone playing with the kiosk, a cashier must not wait for the owner
        await Desk.SetPausedAsync(false);
        await Should.ThrowAsync<Exception>(() => Desk.SetUnpaidMinutesAsync(60));
        await Should.ThrowAsync<Exception>(() => Desk.SetPhonesEnabledAsync(true));
        await Should.ThrowAsync<Exception>(() => Desk.NewPhoneCodeAsync());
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
        await kiosk.SaveAsync("192.168.1.20", Guid.NewGuid(), "KEY", "Door kiosk", "Kape Diem", "246810");
        (await kiosk.GetAsync())!.ExitPinHash.ShouldNotBe("246810");

        await Should.ThrowAsync<ValidationException>(() => kiosk.LeaveAsync("111111"));
        await kiosk.ChangeAddressAsync("246810", "192.168.1.30");
        (await kiosk.GetAsync())!.TillAddress.ShouldBe("192.168.1.30");

        foreach (var minutes in new[] { 1, 5, 15, 60, 60 }) // guessing gets slower and slower
        {
            for (var i = 0; i < KioskPinGuard.MaxTries; i++)
            {
                (await Should.ThrowAsync<ValidationException>(() => kiosk.LeaveAsync("111111"))).Message.ShouldContain("not right");
            }

            (await Should.ThrowAsync<ValidationException>(() => kiosk.LeaveAsync("246810"))).Message.ShouldContain($"Wait {minutes} minute");
            _app.Clock.UtcNow = _app.Clock.UtcNow.AddMinutes(minutes);
        }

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

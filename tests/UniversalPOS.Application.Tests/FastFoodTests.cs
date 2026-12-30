using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Reports;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Licensing;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Tests;

/// <summary>Sprint 12 Steps 2 to 5: fast orders, sizes and meals, the ready list, recipes and ingredient stock.</summary>
public sealed class FastFoodTests : IDisposable
{
    private readonly TestApp _app = new();
    private Guid _burgers;
    private Guid _drinks;
    private Guid _burger;
    private Guid _fries;
    private Guid _coke;
    private Guid _cheese;
    private readonly AddOnGroup _extras = new(Guid.CreateVersion7(), "Changes", 0, 2, [], [], []);

    private FakeStore Store => _app.Store;
    private FastFoodHandler Fast => _app.Get<FastFoodHandler>();
    private OpenOrderHandler Orders => _app.Get<OpenOrderHandler>();
    private CheckoutHandler Checkout => _app.Get<CheckoutHandler>();
    private RecipeHandler Recipes => _app.Get<RecipeHandler>();
    private AddOnGroup Extras => Store.FoodSettingsValue.AddOnGroups.Single();

    public void Dispose() => _app.Dispose();

    private Guid Unit(string code) => Store.Units.Single(u => u.Code == code).Id;

    private Task<Guid> MenuAsync(string sku, string name, decimal price, Guid? category, ProductType type = ProductType.Menu, string unit = "ORDER") =>
        _app.Get<ProductManagementHandler>().CreateAsync(new CreateProductCommand(sku, name, null, type, Unit(unit),
            Store.TaxCategories.Single(t => t.Code == DefaultTaxCategories.Vat).Id, category, null, false, null, price));

    /// <summary>A store that sells everything: cheeseburger ₱99, fries ₱45, Coke ₱40, extra cheese ₱15; kitchen and drinks stations.</summary>
    private async Task SetUpAsync(bool stations = true)
    {
        var business = await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        await _app.Get<SignInHandler>().SignInWithPinAsync("owner", "135790");
        await _app.Get<UserManagementHandler>().CreateAsync(new CreateUserCommand("carl", "Carl Cashier", "975310", null,
            [business.BranchId], [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Cashier).Id, null)]));
        var setup = _app.Get<CatalogSetupHandler>();
        _burgers = await setup.SaveCategoryAsync(new SaveCategoryCommand(null, "Burgers", null));
        _drinks = await setup.SaveCategoryAsync(new SaveCategoryCommand(null, "Drinks", null));
        _burger = await MenuAsync("BURGER", "Cheeseburger", 99, _burgers);
        _fries = await MenuAsync("FRIES", "Fries", 45, _burgers);
        _coke = await MenuAsync("COKE", "Coke", 40, _drinks);
        _cheese = await MenuAsync("CHEESE", "Extra cheese", 15, null);
        await _app.Get<FoodHandler>().SaveSettingsAsync(new SaveFoodSettingsCommand(FoodSettings.Default with
        {
            AddOnGroups = [_extras with { Options = [new("No onion"), new("Extra cheese", _cheese)], ProductIds = [_burger] }],
            Stations = stations ? [new KitchenStation(Guid.CreateVersion7(), "Kitchen", [_burgers]), new KitchenStation(Guid.CreateVersion7(), "Drinks", [_drinks])] : null,
            ServiceChargePercent = 10,
        }));
        await _app.Get<StoreModulesHandler>().SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(true, true, true, false)));
    }

    private CartInput Cart(params CartLineInput[] lines) => new(PriceMode.Auto, lines, OrderType: OrderType.DineIn, FastFood: true);

    private CartLineInput Line(Guid product, decimal quantity = 1, string unit = "ORDER") => new(product, Unit(unit), quantity);

    private Task<CompleteSaleResult> PayAsync(CartInput cart, decimal cash = 1000) =>
        Checkout.CompleteAsync(new CompleteSaleCommand(cart, [new TenderInput("CASH", cash)]));

    private static string Text(ReceiptDocument d) => string.Join("\n", ReceiptBuilder.ToText(d));

    /// <summary>Burger meal: fries ₱35 (large ₱50), Coke ₱25 (large ₱35 in the size given).</summary>
    private async Task<MealOffer> MealAsync(Guid? friesUnit = null, Guid? largeFries = null)
    {
        var order = Unit("ORDER");
        var meal = new MealOffer(Guid.CreateVersion7(), "Burger meal", [_burger], [],
        [
            new MealPart(Guid.CreateVersion7(), "Side", [new MealChoice(_fries, friesUnit ?? order, 35, largeFries, largeFries is null ? null : 50)]),
            new MealPart(Guid.CreateVersion7(), "Drink", [new MealChoice(_coke, order, 25)]),
        ]);
        await Fast.SaveSettingsAsync(new SaveFastFoodCommand((await Fast.GetSettingsAsync()) with { Meals = [meal] }));
        return meal;
    }

    private CartLineInput[] MealLines(MealOffer meal, decimal quantity = 1, bool large = false) =>
    [
        Line(_burger, quantity) with { MealId = meal.Id, MealLarge = large },
        .. meal.Parts.Select(p => new CartLineInput(p.Choices[0].ProductId, p.Choices[0].For(large).UnitId, quantity, AddOnOf: 0, AddOnGroupId: p.Id)),
    ];

    [Fact]
    public async Task A_senior_gets_the_discount_on_one_whole_take_out_meal_and_an_extra_is_not_a_fourth_item()
    {
        await SetUpAsync();
        var meal = await MealAsync();
        IReadOnlyList<UniversalPOS.Domain.Sales.SpecialPick> hers = [new UniversalPOS.Domain.Sales.SpecialPick(0, 1)];
        var lines = MealLines(meal).Append(new CartLineInput(_cheese, Unit("ORDER"), 1, AddOnOf: 0, AddOnGroupId: Extras.Id)).Select(l => l with { Picks = hers }).ToArray();
        var cart = Cart(lines) with
        {
            OrderType = OrderType.TakeOut,
            Special = new SpecialDiscountInput("SC", "Lola Remedios", "OSCA-111", Split: UniversalPOS.Domain.Compliance.GroupSplit.PickItems),
        };

        var priced = await _app.Get<TillService>().PriceAsync(cart);
        priced.SpecialDiscounts.ShouldBeGreaterThan(0);
        priced.Lines.ShouldAllBe(l => l.HasSpecial);
        await Should.ThrowAsync<ValidationException>(() => _app.Get<TillService>().PriceAsync(cart with { Lines = [.. lines, Line(_coke) with { Picks = hers }] }));
    }

    // ---- Step 2 ----
    [Fact]
    public async Task Paying_a_fast_order_gives_a_number_a_receipt_and_a_ticket_per_station_in_one_go()
    {
        await SetUpAsync();
        await _app.Get<SignInHandler>().SignInWithPinAsync("carl", "975310");
        (await Orders.NextCodeAsync()).ShouldBe("A1");
        var paid = await PayAsync(Cart(Line(_burger, 2), Line(_coke)) with { CustomerName = "Ana" });

        paid.Total.ShouldBe(238m); // no service charge on a fast order
        paid.OrderCode.ShouldBe("A1");
        paid.KitchenTickets!.Select(t => t.StationName).ShouldBe(["Kitchen", "Drinks"]);
        var kitchen = Text(paid.KitchenTickets![0].Document);
        kitchen.ShouldContain("ORDER A1 Ana");
        kitchen.ShouldContain("2 x Cheeseburger");
        kitchen.ShouldNotContain("Coke");
        var receipt = Text(await Checkout.GetReceiptAsync(paid.SaleId, PaperWidth.Mm58));
        receipt.ShouldContain("YOUR ORDER NUMBER");
        receipt.ShouldContain("A1");

        var order = Store.OpenOrders.ShouldHaveSingleItem();
        (order.Status, order.SaleId, order.KitchenStatus).ShouldBe((OpenOrderStatus.Paid, paid.SaleId, KitchenStatus.Preparing));
        Store.Sales.Single().OrderCode.ShouldBe("A1");
        Store.Outbox.ShouldContain(o => o.EventType == OpenOrderEvents.Closed);
        (await Orders.ListAsync()).ShouldBeEmpty(); // it is not a Carinderia open order
        (await Orders.NextCodeAsync()).ShouldBe("A2");
    }

    [Fact]
    public async Task The_number_is_shared_with_Carinderia_orders_starts_again_each_day_and_carries_the_device_letter()
    {
        await SetUpAsync();
        var open = await Orders.SaveAsync(new SaveOpenOrderCommand(null, null, OrderType.DineIn, 1, Cart(Line(_coke)) with { FastFood = false }));
        open.Number.ShouldBe(1);
        await Orders.SetLetterAsync("c");
        (await PayAsync(Cart(Line(_burger)))).OrderCode.ShouldBe("C2");
        await Should.ThrowAsync<ValidationException>(() => Orders.SetLetterAsync("12"));
        _app.Clock.Advance(TimeSpan.FromDays(1));
        (await Orders.NextCodeAsync()).ShouldBe("C1");
    }

    [Fact]
    public async Task Kitchen_tickets_can_be_switched_off_and_the_order_is_still_on_the_ready_list()
    {
        await SetUpAsync();
        await Fast.SaveSettingsAsync(new SaveFastFoodCommand(FastFoodSettings.Default with { PrintKitchenTickets = false }));
        var paid = await PayAsync(Cart(Line(_burger)));
        paid.KitchenTickets.ShouldBeEmpty();
        Store.KitchenTickets.ShouldBeEmpty();
        var row = (await Orders.ReadyListAsync()).Preparing.ShouldHaveSingleItem();
        (await Should.ThrowAsync<ValidationException>(() => Orders.TicketsAgainAsync(row.Id, PaperWidth.Mm80))).Message.ShouldContain("switched off");
    }

    [Fact]
    public async Task A_store_without_the_module_refuses_fast_orders_and_an_order_type_is_needed()
    {
        await SetUpAsync();
        await Should.ThrowAsync<ValidationException>(() => PayAsync(Cart(Line(_burger)) with { OrderType = OrderType.None }));
        await _app.Get<StoreModulesHandler>().SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(true, true, false, false)));
        (await Should.ThrowAsync<ValidationException>(() => PayAsync(Cart(Line(_burger))))).Message.ShouldContain("Fast food and café is off");
        Store.Sales.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_board_keeps_the_owners_order_and_a_sold_out_item_keeps_its_place()
    {
        await SetUpAsync();
        (await Fast.BoardAsync()).IsArranged.ShouldBeFalse();
        (await Fast.BoardAsync()).Categories.Select(c => c.Name).ShouldBe(["Burgers", "Drinks", "Menu"]);

        FastCategory[] board = [new(Guid.CreateVersion7(), "Favourites", [_coke, _burger, _fries]), new(Guid.CreateVersion7(), "Drinks", [_coke])];
        await Fast.SaveSettingsAsync(new SaveFastFoodCommand(FastFoodSettings.Default with { Board = board }));
        await _app.Get<FoodHandler>().SetAvailabilityAsync(new SetMenuAvailabilityCommand([_burger], false));
        var view = await Fast.BoardAsync();
        view.IsArranged.ShouldBeTrue();
        view.Categories[0].Tiles.Select(t => t.Name).ShouldBe(["Coke", "Cheeseburger", "Fries"]);
        view.Categories[0].Tiles.Select(t => t.SoldOut).ShouldBe([false, true, false]);
        await Should.ThrowAsync<ValidationException>(() => PayAsync(Cart(Line(_burger))));

        // Carinderia leaves out what is on the board.
        (await _app.Get<TillService>().ListTilesAsync(null, null, menuOnly: true)).Select(t => t.Name).ShouldBe(["Extra cheese"]);

        await _app.Get<SignInHandler>().SignInWithPinAsync("carl", "975310");
        await Should.ThrowAsync<ForbiddenException>(() => Fast.SaveSettingsAsync(new SaveFastFoodCommand(FastFoodSettings.Default)));
    }

    [Fact]
    public async Task A_held_fast_order_remembers_where_it_came_from()
    {
        await SetUpAsync();
        var id = await Checkout.HoldAsync(new HoldCartCommand(Cart(Line(_burger))));
        (await Checkout.ListHeldAsync()).Single().FastFood.ShouldBeTrue();
        (await Checkout.ResumeAsync(id)).FastFood.ShouldBeTrue();
    }

    // ---- Step 3 ----
    [Fact]
    public async Task Sizes_have_their_own_prices_and_the_item_is_sold_only_by_size()
    {
        await SetUpAsync();
        await Fast.SaveSizesAsync(new SaveSizesCommand(_coke, [new("Medium", 40), new("Large", 55), new("Extra large", 70)]));
        (await Fast.GetSizesAsync(_coke)).Select(s => (s.Name, s.Price)).ShouldBe([("Medium", 40m), ("Large", 55m), ("Extra large", 70m)]);
        Store.Units.ShouldContain(u => u.Code == "EXTRA-LARGE");
        var tile = (await Fast.BoardAsync()).Categories.SelectMany(c => c.Tiles).Single(t => t.ProductId == _coke);
        (tile.Price, tile.HasSizes).ShouldBe((40m, true));

        (await Should.ThrowAsync<ValidationException>(() => PayAsync(Cart(Line(_coke))))).Message.ShouldContain("Choose the size");
        var paid = await PayAsync(Cart(Line(_coke, 2, "LARGE")));
        paid.Total.ShouldBe(110m);
        Store.Sales.Single().Lines.Single().Name.ShouldBe("Coke (Large)");
        Text(paid.KitchenTickets!.Single().Document).ShouldContain("2 x Coke (Large)");

        // Another item shares the size; a size taken away is no longer sold, and old sales keep their name.
        await Fast.SaveSizesAsync(new SaveSizesCommand(_fries, [new("large", 65)]));
        Store.Units.Count(u => u.Code == "LARGE").ShouldBe(1);
        await Fast.SaveSizesAsync(new SaveSizesCommand(_coke, [new("Medium", 42)]));
        (await Fast.GetSizesAsync(_coke)).ShouldHaveSingleItem().Price.ShouldBe(42m);
        await Should.ThrowAsync<ValidationException>(() => PayAsync(Cart(Line(_coke, 1, "LARGE"))));
        await Fast.SaveSizesAsync(new SaveSizesCommand(_coke, []));
        (await PayAsync(Cart(Line(_coke)))).Total.ShouldBe(40m);
    }

    [Fact]
    public async Task A_meal_adds_its_parts_at_the_meal_price_and_each_part_prints_at_its_own_station()
    {
        await SetUpAsync();
        var meal = await MealAsync();
        var choices = await Fast.ChoicesForAsync(_burger);
        choices.Meals.Single().Price.ShouldBe(60m);
        choices.Meals.Single().LargePrice.ShouldBeNull();
        choices.Groups.Single().Name.ShouldBe("Changes");
        choices.HasChoices.ShouldBeTrue();

        var lines = MealLines(meal, 2).Append(new CartLineInput(_cheese, Unit("ORDER"), 2, AddOnOf: 0, AddOnGroupId: Extras.Id)).ToArray();
        lines[0] = lines[0] with { Note = "No onion" };
        var paid = await PayAsync(Cart(lines));
        paid.Total.ShouldBe(2 * (99m + 35 + 25 + 15));
        var sale = Store.Sales.Single();
        sale.Lines[0].MealName.ShouldBe("Burger meal");
        sale.Lines.Skip(1).ShouldAllBe(l => l.ParentLineNumber == 1);
        Text(await Checkout.GetReceiptAsync(paid.SaleId, PaperWidth.Mm80)).ShouldContain("Burger meal");

        var kitchen = Text(paid.KitchenTickets!.Single(t => t.StationName == "Kitchen").Document);
        kitchen.ShouldContain("2 x Cheeseburger - Burger meal");
        kitchen.ShouldContain("+ Fries");
        kitchen.ShouldContain("+ Extra cheese"); // stays with its burger
        kitchen.ShouldContain("* No onion");
        kitchen.ShouldNotContain("Coke");
        var bar = Text(paid.KitchenTickets!.Single(t => t.StationName == "Drinks").Document);
        bar.ShouldContain("2 x Coke");
        bar.ShouldContain("(for Cheeseburger - Burger meal)");
    }

    [Fact]
    public async Task A_large_meal_takes_the_large_size_and_an_incomplete_or_changed_meal_is_refused()
    {
        await SetUpAsync();
        await Fast.SaveSizesAsync(new SaveSizesCommand(_fries, [new("Regular", 45), new("Large", 65)]));
        var meal = await MealAsync(Unit("REGULAR"), Unit("LARGE"));
        (await Fast.ChoicesForAsync(_burger)).Meals.Single().LargePrice.ShouldBe(75m);

        (await PayAsync(Cart(MealLines(meal, 1, large: true)))).Total.ShouldBe(99m + 50 + 25);
        Store.Sales.Single().Lines[0].MealName.ShouldBe("Burger meal (Large)");
        Store.Sales.Single().Lines[1].Name.ShouldBe("Fries (Large)");

        var good = MealLines(meal);
        await Should.ThrowAsync<ValidationException>(() => PayAsync(Cart(good[0], good[1]))); // no drink
        await Should.ThrowAsync<ValidationException>(() => PayAsync(Cart(good[0], good[1] with { UnitId = Unit("LARGE") }, good[2]))); // large fries, normal meal
        await Should.ThrowAsync<ValidationException>(() => PayAsync(Cart(good[0], good[1] with { Quantity = 2 }, good[2])));
        await Should.ThrowAsync<ValidationException>(() => PayAsync(Cart(good) with { FastFood = false })); // meals are for fast orders
        await Should.ThrowAsync<ValidationException>(() => Fast.SaveSizesAsync(new SaveSizesCommand(_fries, [new("Regular", 45)]))); // the meal uses Large

        // Fries run out: the meal can't be sold and is not offered.
        await _app.Get<FoodHandler>().SetAvailabilityAsync(new SetMenuAvailabilityCommand([_fries], false));
        (await Fast.ChoicesForAsync(_burger)).Meals.ShouldBeEmpty();
        Store.Sales.Count.ShouldBe(1);
    }

    // ---- Step 4 ----
    [Fact]
    public async Task The_ready_list_moves_orders_marks_late_ones_and_undoes_a_wrong_tap()
    {
        await SetUpAsync();
        await PayAsync(Cart(Line(_burger)));
        _app.Clock.Advance(TimeSpan.FromMinutes(11));
        await PayAsync(Cart(Line(_coke)));
        var list = await Orders.ReadyListAsync();
        list.Preparing.Select(o => (o.Code, o.IsLate, o.Minutes)).ShouldBe([("A1", true, 11), ("A2", false, 0)]);
        list.Preparing[0].Items.ShouldBe(["1 x Cheeseburger"]);
        list.Waiting.ShouldBe(2);

        var first = list.Preparing[0].Id;
        await Orders.MarkReadyAsync(first);
        (await Orders.ReadyListAsync()).Ready.Single().Code.ShouldBe("A1");
        await Orders.MarkClaimedAsync(first);
        (await Orders.ReadyListAsync()).Claimed.Single().Code.ShouldBe("A1");
        await Orders.UndoReadyAsync(first);
        (await Orders.ReadyListAsync()).Ready.Single().Code.ShouldBe("A1");
        Store.Outbox.Count(o => o.EventType == OpenOrderEvents.Kitchen).ShouldBe(3);

        var day = DateOnly.FromDateTime(_app.Clock.UtcNow.AddHours(8).DateTime);
        var report = await _app.Get<ReportsHandler>().RunAsync(ReportKind.FastLateOrders, day, day);
        report.Rows.Single()[1].ShouldBe("A1");
        report.Totals![1].ShouldBe("1 late of 2");
    }

    [Fact]
    public async Task A_ticket_can_be_printed_again_and_voiding_the_sale_stops_the_order()
    {
        await SetUpAsync();
        var paid = await PayAsync(Cart(Line(_burger)));
        var id = Store.OpenOrders.Single().Id;
        Text((await Orders.TicketsAgainAsync(id, PaperWidth.Mm80)).Single().Document).ShouldContain("PRINTED AGAIN");
        Store.KitchenTickets.Count.ShouldBe(1);
        (await _app.Get<SalesQueries>().GetAsync(paid.SaleId)).OrderInKitchen.ShouldBeTrue();
        await Checkout.VoidAsync(new VoidSaleCommand(paid.SaleId, "Wrong order"));
        (await Orders.ReadyListAsync()).Waiting.ShouldBe(0);
        Store.OpenOrders.Single().KitchenStatus.ShouldBe(KitchenStatus.Stopped);
        (await _app.Get<SalesQueries>().GetAsync(paid.SaleId)).OrderInKitchen.ShouldBeFalse();
    }

    // ---- Step 5 ----
    private async Task<(Guid Bun, Guid Beans)> IngredientsAsync()
    {
        var bun = await MenuAsync("BUN", "Burger bun", 10, null, ProductType.Stock, "PC");
        var beans = await MenuAsync("BEANS", "Coffee beans", 900, null, ProductType.Stock, "KG");
        await _app.Get<InventoryHandler>().SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, "Supplier", null, null, null,
            [new StockLineInput(bun, Unit("PC"), 10, 6m), new StockLineInput(beans, Unit("KG"), 1, 800m)], Post: true, Area: BusinessArea.FastFood));
        return (bun, beans);
    }

    private decimal OnHand(Guid id) => Store.Balances.Single(b => b.ProductId == id && b.Area == BusinessArea.FastFood).OnHand.Value;

    [Fact]
    public async Task A_paid_sale_takes_the_ingredients_out_and_puts_their_cost_on_the_line_and_a_void_puts_them_back()
    {
        await SetUpAsync();
        var (bun, beans) = await IngredientsAsync();
        await Recipes.SaveAsync(new SaveRecipeCommand(_burger, Unit("ORDER"), [new(bun, Unit("PC"), 1)]));
        await Recipes.SaveAsync(new SaveRecipeCommand(_coke, Unit("ORDER"), [new(beans, Unit("G"), 18)])); // 18 G of a KG product

        var paid = await PayAsync(Cart(Line(_burger, 3), Line(_coke, 2), Line(_fries)));
        OnHand(bun).ShouldBe(7);
        OnHand(beans).ShouldBe(0.964m);
        var sale = Store.Sales.Single();
        sale.Lines.Select(l => l.CostAmount.Amount).ShouldBe([18m, 28.8m, 0m]);
        var moves = Store.Movements.Where(m => m.DocumentId == sale.Id).ToList();
        moves.Count.ShouldBe(2);
        moves.ShouldAllBe(m => m.Type == StockMovementType.Ingredient);

        await Checkout.VoidAsync(new VoidSaleCommand(paid.SaleId, "Wrong order"));
        OnHand(bun).ShouldBe(10);
        OnHand(beans).ShouldBe(1);
        Store.Movements.Where(m => m.Type == StockMovementType.Ingredient).Sum(m => m.QuantityDelta.Value).ShouldBe(0);
    }

    [Fact]
    public async Task A_size_uses_its_own_recipe_or_the_items_and_meal_parts_use_theirs_and_stock_may_go_below_zero()
    {
        await SetUpAsync();
        var (bun, beans) = await IngredientsAsync();
        await Fast.SaveSizesAsync(new SaveSizesCommand(_coke, [new("Medium", 40), new("Large", 55)]));
        await Recipes.SaveAsync(new SaveRecipeCommand(_coke, Unit("ORDER"), [new(beans, Unit("G"), 10)]));
        await Recipes.SaveAsync(new SaveRecipeCommand(_coke, Unit("LARGE"), [new(beans, Unit("G"), 25)]));
        await Recipes.SaveAsync(new SaveRecipeCommand(_fries, Unit("ORDER"), [new(bun, Unit("PC"), 6)]));

        await PayAsync(Cart(Line(_coke, 1, "MEDIUM"), Line(_coke, 1, "LARGE")));
        OnHand(beans).ShouldBe(0.965m);
        await PayAsync(Cart(Line(_fries, 2))); // 12 buns, 10 on hand
        OnHand(bun).ShouldBe(-2);

        var rows = (await Recipes.ListAsync()).Where(r => r.ProductId == _coke).ToList();
        rows.Select(r => (r.SizeName, r.HasOwnRecipe, r.Cost)).ShouldBe([("All sizes", true, null), ("Medium", false, 8m), ("Large", true, 20m)]);
        rows[2].CostPercent.ShouldBe(36.4m);
        (await Recipes.GetAsync(_coke, Unit("MEDIUM"))).FallbackNote.ShouldNotBeNull();
        (await Recipes.GetAsync(_coke, Unit("LARGE"))).Ingredients.Single().Quantity.ShouldBe(25);

        // Emptying the size's recipe gives it the item's again.
        await Recipes.SaveAsync(new SaveRecipeCommand(_coke, Unit("LARGE"), []));
        await PayAsync(Cart(Line(_coke, 1, "LARGE")));
        OnHand(beans).ShouldBe(0.955m);

        var cost = await _app.Get<ReportsHandler>().RunAsync(ReportKind.FoodCost, new DateOnly(2026, 12, 12), new DateOnly(2026, 12, 12));
        cost.Rows.ShouldContain(r => r[0] == "Coke" && r[1] == "Large" && r[3] == "8.00");
    }

    [Fact]
    public async Task Only_stock_products_are_ingredients_and_a_plan_without_recipes_takes_nothing_out()
    {
        await SetUpAsync();
        var (bun, _) = await IngredientsAsync();
        await Should.ThrowAsync<ValidationException>(() => Recipes.SaveAsync(new SaveRecipeCommand(_burger, Unit("ORDER"), [new(_coke, Unit("ORDER"), 1)])));
        await Should.ThrowAsync<ValidationException>(() => Recipes.SaveAsync(new SaveRecipeCommand(bun, Unit("PC"), [])));
        await Should.ThrowAsync<ValidationException>(() => Recipes.SaveAsync(new SaveRecipeCommand(_burger, Unit("ORDER"), [new(bun, Unit("PC"), 0)])));
        await Recipes.SaveAsync(new SaveRecipeCommand(_burger, Unit("ORDER"), [new(bun, Unit("PC"), 1)]));

        _app.Cloud.Plan = new(Guid.Empty, Guid.Empty, "BASIC", "Basic", ["fastfood", "store"], null, null, false, null, 7, _app.Clock.UtcNow);
        await _app.Get<Devices.DeviceCloudLinkHandler>().LinkBusinessAsync(new Devices.LinkBusinessCommand("abcd-efgh-jkmn", "owner-password-1"));
        await PayAsync(Cart(Line(_burger)));
        OnHand(bun).ShouldBe(10);
        (await Should.ThrowAsync<ValidationException>(() => Recipes.SaveAsync(new SaveRecipeCommand(_burger, Unit("ORDER"), [])))).Message.ShouldContain("Recipes");
    }
}

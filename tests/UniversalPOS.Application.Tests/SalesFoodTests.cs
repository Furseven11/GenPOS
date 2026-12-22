using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Tests;

/// <summary>Sprint 08e: carinderia counter (order type, menu items, sold out, add-ons and set meals).</summary>
public sealed class SalesFoodTests : IDisposable
{
    private const string OwnerPin = "135790";
    private const string CashierPin = "975310";

    private readonly TestApp _app = new();
    private Guid _branchId;

    private FakeStore Store => _app.Store;
    private ProductManagementHandler Products => _app.Get<ProductManagementHandler>();
    private TillService Till => _app.Get<TillService>();
    private CheckoutHandler Checkout => _app.Get<CheckoutHandler>();
    private FoodHandler Food => _app.Get<FoodHandler>();

    public void Dispose() => _app.Dispose();

    private Guid Unit(string code) => Store.Units.Single(u => u.Code == code).Id;

    private Guid Tax(string code) => Store.TaxCategories.Single(t => t.Code == code).Id;

    private async Task SetUpAsync()
    {
        var business = await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        _branchId = business.BranchId;
        await _app.Get<SignInHandler>().SignInWithPinAsync("owner", OwnerPin);
        await _app.Get<UserManagementHandler>().CreateAsync(new CreateUserCommand("carl", "Carl Cashier", CashierPin, null,
            [business.BranchId], [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Cashier).Id, null)]));
    }

    private Task<Guid> MenuAsync(string sku, string name, decimal price) =>
        Products.CreateAsync(new CreateProductCommand(sku, name, null, ProductType.Menu, Unit("ORDER"), Tax(DefaultTaxCategories.Vat), null, null,
            false, null, price));

    private async Task<Guid> CokeAsync()
    {
        var id = await Products.CreateAsync(new CreateProductCommand("COKE", "Coke mismo", null, ProductType.Stock, Unit("PC"),
            Tax(DefaultTaxCategories.Vat), null, null, false, null, 20m));
        await _app.Get<InventoryHandler>().SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, "Supplier", null, null, null,
            [new StockLineInput(id, Unit("PC"), 24, 15m)], Post: true));
        return id;
    }

    private sealed record Menu(Guid Adobo, Guid Rice, Guid MealA, Guid Coke, AddOnGroup RiceGroup, AddOnGroup DrinkGroup);

    /// <summary>Adobo ₱60, plain rice ₱15 (offered with adobo), Meal A ₱99 with a Coke included (₱0) and a spicy note.</summary>
    private async Task<Menu> MenuSetUpAsync()
    {
        var adobo = await MenuAsync("ADOBO", "Pork adobo", 60m);
        var rice = await MenuAsync("RICE", "Plain rice", 15m);
        var meal = await MenuAsync("MEALA", "Meal A", 99m);
        var coke = await CokeAsync();
        var riceGroup = new AddOnGroup(Guid.CreateVersion7(), "Rice", 0, 2, [new("Plain rice", rice), new("Walang kanin")], [adobo, meal], []);
        var drinkGroup = new AddOnGroup(Guid.CreateVersion7(), "Drink", 1, 1, [new("Coke mismo", coke, 0m), new("Spicy")], [meal], []);
        await Food.SaveSettingsAsync(new SaveFoodSettingsCommand(new FoodSettings(true, OrderType.DineIn, null, [riceGroup, drinkGroup])));
        return new Menu(adobo, rice, meal, coke, riceGroup, drinkGroup);
    }

    [Fact]
    public async Task A_take_out_order_keeps_the_order_type_add_ons_under_their_item_notes_and_an_included_drink()
    {
        await SetUpAsync();
        var m = await MenuSetUpAsync();
        var cart = new CartInput(PriceMode.Auto,
        [
            new CartLineInput(m.Adobo, Unit("ORDER"), 1, Note: "walang sibuyas"),
            new CartLineInput(m.Rice, Unit("ORDER"), 2, AddOnOf: 0, AddOnGroupId: m.RiceGroup.Id),
            new CartLineInput(m.MealA, Unit("ORDER"), 1, Note: "Spicy"),
            new CartLineInput(m.Coke, Unit("PC"), 1, AddOnOf: 2, AddOnGroupId: m.DrinkGroup.Id),
        ], OrderType: OrderType.TakeOut);

        var priced = await Till.PriceAsync(cart);
        var result = await Checkout.CompleteAsync(new CompleteSaleCommand(cart, [new TenderInput("CASH", 200m)]));

        priced.Total.ShouldBe(189m); // 60 + 2 × 15 + 99 + Coke included
        priced.Lines[1].AddOnOf.ShouldBe(0);
        priced.Lines[3].UnitPrice.ShouldBe(0m);
        priced.Lines[3].PriceSource.ShouldBe(LinePriceSource.AddOn);
        priced.Lines[0].IsMenuItem.ShouldBeTrue();
        var sale = Store.Sales.Single(s => s.Id == result.SaleId);
        sale.OrderType.ShouldBe(OrderType.TakeOut);
        sale.Lines[0].Note.ShouldBe("walang sibuyas");
        sale.Lines[1].ParentLineNumber.ShouldBe(1);
        sale.Lines[3].ParentLineNumber.ShouldBe(3);
        sale.Lines[0].TracksStock.ShouldBeFalse(); // menu items are not counted
        Store.Movements.ShouldContain(mv => mv.DocumentId == sale.Id && mv.ProductId == m.Coke && mv.QuantityDelta.Value == -1m);
        Store.Movements.ShouldNotContain(mv => mv.DocumentId == sale.Id && mv.ProductId == m.Adobo);
        Store.Outbox.ShouldContain(o => o.EventType == SalesEvents.SaleCompleted && System.Text.Json.JsonSerializer.Serialize(o.Payload, System.Text.Json.JsonSerializerOptions.Web)
            .Contains("\"orderType\":\"TakeOut\"", StringComparison.Ordinal));

        var receipt = string.Join("\n", ReceiptBuilder.ToText(await Checkout.GetReceiptAsync(result.SaleId, PaperWidth.Mm80)));
        receipt.ShouldContain("TAKE-OUT");
        receipt.ShouldContain("+ Plain rice");
        receipt.ShouldContain("* walang sibuyas");
    }

    [Fact]
    public async Task Menu_items_get_the_SC_PWD_flag_by_default()
    {
        await SetUpAsync();
        var adobo = await MenuAsync("ADOBO", "Pork adobo", 60m);

        Store.Products.Single(p => p.Id == adobo).ScPwdQualified.ShouldBeTrue();
    }

    [Fact]
    public async Task A_sold_out_dish_cannot_be_sold_and_leaves_the_menu_chip_until_ticked_available()
    {
        await SetUpAsync();
        var m = await MenuSetUpAsync();
        await _app.Get<SignInHandler>().SignInWithPinAsync("carl", CashierPin);

        (await Food.SetAvailabilityAsync(new SetMenuAvailabilityCommand([m.Adobo], false))).ShouldBe(1);

        var ex = await Should.ThrowAsync<ValidationException>(() => Till.PriceAsync(new CartInput(PriceMode.Auto, [new CartLineInput(m.Adobo, Unit("ORDER"), 1)])));
        ex.Message.ShouldContain("sold out");
        var menuTiles = await Till.ListTilesAsync(null, null, menuOnly: true);
        menuTiles.ShouldNotContain(t => t.ProductId == m.Adobo);
        menuTiles.ShouldContain(t => t.ProductId == m.MealA && t.HasAddOns);
        (await Till.ListTilesAsync("adobo", null)).Single().SoldOut.ShouldBeTrue();
        (await Food.ListMenuAsync()).Single(r => r.ProductId == m.Adobo).Available.ShouldBeFalse();
        Store.Outbox.ShouldContain(o => o.EventType == FoodEvents.AvailabilitySet);

        (await Food.SetAvailabilityAsync(new SetMenuAvailabilityCommand([m.Adobo], true))).ShouldBe(1);
        (await Till.PriceAsync(new CartInput(PriceMode.Auto, [new CartLineInput(m.Adobo, Unit("ORDER"), 1)]))).Total.ShouldBe(60m);
    }

    [Fact]
    public async Task The_Sell_till_leaves_menu_items_to_the_Carinderia_till()
    {
        await SetUpAsync();
        var m = await MenuSetUpAsync();

        var store = await Till.ListTilesAsync(null, null, exceptMenu: true);
        store.ShouldContain(t => t.ProductId == m.Coke);
        store.ShouldNotContain(t => t.ProductId == m.Adobo || t.ProductId == m.Rice || t.ProductId == m.MealA);
        var food = await Till.ListTilesAsync(null, null, menuOnly: true, exceptMenu: true);
        food.ShouldNotContain(t => t.ProductId == m.Coke);
        food.ShouldContain(t => t.ProductId == m.Adobo);
        (await Till.ListTilesAsync("coke", null, exceptMenu: true)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Dine_in_take_out_and_delivery_need_food_service_on()
    {
        await SetUpAsync();
        var m = await MenuSetUpAsync();
        await Food.SaveSettingsAsync(new SaveFoodSettingsCommand(FoodSettings.Default));

        var ex = await Should.ThrowAsync<ValidationException>(() =>
            Till.PriceAsync(new CartInput(PriceMode.Auto, [new CartLineInput(m.Coke, Unit("PC"), 1)], OrderType: OrderType.DineIn)));
        ex.Message.ShouldContain("food service");
        (await Till.PriceAsync(new CartInput(PriceMode.Auto, [new CartLineInput(m.Coke, Unit("PC"), 1)]))).Total.ShouldBeGreaterThan(0m);
    }

    [Fact]
    public async Task Only_menu_items_can_be_ticked_sold_out()
    {
        await SetUpAsync();
        var coke = await CokeAsync();

        await Should.ThrowAsync<ValidationException>(() => Food.SetAvailabilityAsync(new SetMenuAvailabilityCommand([coke], false)));
    }

    [Fact]
    public async Task Add_ons_are_checked_against_their_group_and_item()
    {
        await SetUpAsync();
        var m = await MenuSetUpAsync();
        var adobo = new CartLineInput(m.Adobo, Unit("ORDER"), 1);

        // Coke is not a choice in the rice group; the drink group is not offered with adobo.
        await Should.ThrowAsync<ValidationException>(() => Till.PriceAsync(new CartInput(PriceMode.Auto,
            [adobo, new CartLineInput(m.Coke, Unit("PC"), 1, AddOnOf: 0, AddOnGroupId: m.RiceGroup.Id)])));
        await Should.ThrowAsync<ValidationException>(() => Till.PriceAsync(new CartInput(PriceMode.Auto,
            [adobo, new CartLineInput(m.Coke, Unit("PC"), 1, AddOnOf: 0, AddOnGroupId: m.DrinkGroup.Id)])));

        // An add-on must follow its item, and its price can't be changed at the till.
        await Should.ThrowAsync<ValidationException>(() => Till.PriceAsync(new CartInput(PriceMode.Auto,
            [new CartLineInput(m.Rice, Unit("ORDER"), 1, AddOnOf: 1, AddOnGroupId: m.RiceGroup.Id), adobo])));
        await Should.ThrowAsync<ValidationException>(() => Till.PriceAsync(new CartInput(PriceMode.Auto,
            [new CartLineInput(m.MealA, Unit("ORDER"), 1), new CartLineInput(m.Coke, Unit("PC"), 1, OverridePrice: 5m, AddOnOf: 0, AddOnGroupId: m.DrinkGroup.Id)])));

        // Pick at most one drink.
        var meal = new CartLineInput(m.MealA, Unit("ORDER"), 1);
        var coke = new CartLineInput(m.Coke, Unit("PC"), 1, AddOnOf: 0, AddOnGroupId: m.DrinkGroup.Id);
        await Should.ThrowAsync<ValidationException>(() => Till.PriceAsync(new CartInput(PriceMode.Auto, [meal, coke, coke])));
    }

    [Fact]
    public async Task The_till_lists_the_add_ons_of_an_item_with_their_prices()
    {
        await SetUpAsync();
        var m = await MenuSetUpAsync();

        var groups = await Till.AddOnsForAsync(m.MealA);

        groups.Select(g => g.Name).ShouldBe(["Rice", "Drink"]);
        groups[0].Choices.Single(c => c.Name == "Plain rice").Price.ShouldBe(15m);
        groups[0].Choices.Single(c => c.Name == "Walang kanin").ProductId.ShouldBeNull();
        groups[1].Choices.Single(c => c.Name == "Coke mismo").Price.ShouldBe(0m);
        groups[1].MinChoices.ShouldBe(1);
        (await Till.AddOnsForAsync(m.Coke)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Food_settings_need_the_food_settings_right_and_are_validated()
    {
        await SetUpAsync();
        var adobo = await MenuAsync("ADOBO", "Pork adobo", 60m);
        await _app.Get<SignInHandler>().SignInWithPinAsync("carl", CashierPin);

        var ex = await Should.ThrowAsync<ApprovalRequiredException>(() =>
            Food.SaveSettingsAsync(new SaveFoodSettingsCommand(new FoodSettings(true, OrderType.TakeOut, null, []))));
        ex.Permission.ShouldBe(Permissions.FoodSettingsEdit);

        await _app.Get<SignInHandler>().SignInWithPinAsync("owner", OwnerPin);
        await Should.ThrowAsync<ValidationException>(() => Food.SaveSettingsAsync(new SaveFoodSettingsCommand(new FoodSettings(true, OrderType.DineIn,
            null, [new AddOnGroup(Guid.CreateVersion7(), "Rice", 2, 1, [new("Plain rice", adobo)], [adobo], [])]))));
        await Should.ThrowAsync<ValidationException>(() => Food.SaveSettingsAsync(new SaveFoodSettingsCommand(new FoodSettings(true, OrderType.DineIn,
            Guid.CreateVersion7(), []))));

        await Food.SaveSettingsAsync(new SaveFoodSettingsCommand(new FoodSettings(true, OrderType.TakeOut, adobo, [])));
        (await Food.GetSettingsAsync()).DefaultOrderType.ShouldBe(OrderType.TakeOut);
        Store.Outbox.ShouldContain(o => o.EventType == FoodEvents.SettingsUpdated);
        Store.Audit.ShouldContain(a => a.Action == "settings.food_updated");
    }
}

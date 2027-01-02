using UniversalPOS.Application.Common;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Sales;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Licensing;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Tests;

/// <summary>Sprint 12 Step 1: modules bought per account, switched per store, chosen on the device.</summary>
public sealed class ModuleTests : IDisposable
{
    private readonly TestApp _app = new();
    private Guid _ice;

    private StoreModulesHandler Modules => _app.Get<StoreModulesHandler>();
    private FoodHandler Food => _app.Get<FoodHandler>();

    public void Dispose() => _app.Dispose();

    private async Task BusinessAsync()
    {
        await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        await _app.Get<SignInHandler>().SignInWithPinAsync("owner", "135790");
        _ice = await _app.Get<Catalog.ProductManagementHandler>().CreateAsync(new Catalog.CreateProductCommand("ICE", "Ice", null, ProductType.Service,
            Pc, _app.Store.TaxCategories.Single(t => t.Code == DefaultTaxCategories.Vat).Id, null, null, false, null, 10m));
    }

    private Guid Pc => _app.Store.Units.Single(u => u.Code == "PC").Id;

    private LicencePayload Licence(params string[] features) => new(Guid.Empty, Guid.Empty, "BASIC", "Basic", features, null, null, false, null, 7, _app.Clock.UtcNow);

    private Task LinkAsync(LicencePayload plan)
    {
        _app.Cloud.Plan = plan;
        return _app.Get<DeviceCloudLinkHandler>().LinkBusinessAsync(new LinkBusinessCommand("abcd-efgh-jkmn", "owner-password-1"));
    }

    private CartInput Cart(OrderType order = OrderType.None) => new(PriceMode.Auto, [new CartLineInput(_ice, Pc, 1)]) { OrderType = order };

    private Task<CompleteSaleResult> SellAsync(OrderType order = OrderType.None) =>
        _app.Get<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(Cart(order), [new TenderInput("CASH", 10)]));

    [Fact]
    public async Task A_store_that_was_never_asked_works_as_before()
    {
        await BusinessAsync();
        (await Modules.ActiveAsync()).ShouldBe(new ActiveModules(true, false, false, true, false));
        await Food.SaveSettingsAsync(new SaveFoodSettingsCommand(FoodSettings.Default with { Enabled = true }));
        (await Modules.ActiveAsync()).ShouldBe(new ActiveModules(true, true, false, true, true));
        (await Modules.GetAsync()).Asked.ShouldBeFalse();
        await SellAsync();
        await SellAsync(OrderType.DineIn);
    }

    [Fact]
    public async Task A_licence_from_before_modules_never_switches_off_store_selling()
    {
        await BusinessAsync();
        await LinkAsync(Licence());
        (await Modules.ActiveAsync()).ShouldBe(new ActiveModules(true, false, false, false, false));
        await SellAsync();
    }

    [Fact]
    public async Task A_grocery_only_store_has_no_food_and_refuses_food_sales()
    {
        await BusinessAsync();
        await Modules.SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(true, false, false, false)));
        await Food.SaveSettingsAsync(new SaveFoodSettingsCommand(FoodSettings.Default with { Enabled = true })); // the answer above decides
        (await Modules.ActiveAsync()).ShouldBe(new ActiveModules(true, false, false, false, false));
        (await Food.GetSettingsAsync()).Enabled.ShouldBeFalse();
        await SellAsync();
        await Should.ThrowAsync<ValidationException>(() => SellAsync(OrderType.TakeOut));
    }

    [Fact]
    public async Task A_cafe_only_store_refuses_store_and_carinderia_sales()
    {
        await BusinessAsync();
        await Modules.SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(false, false, true, false)));
        (await Modules.ActiveAsync()).ShouldBe(new ActiveModules(false, false, true, false, true));
        (await Should.ThrowAsync<ValidationException>(() => SellAsync())).Message.ShouldContain("off for this branch");
        (await Should.ThrowAsync<ValidationException>(() => SellAsync(OrderType.DineIn))).Message.ShouldContain("Carinderia is off");
    }

    [Fact]
    public async Task At_least_one_kind_of_selling_stays_on_and_only_a_bought_one_can_be_switched_on()
    {
        await BusinessAsync();
        await Should.ThrowAsync<ValidationException>(() => Modules.SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(false, false, false, true))));
        await LinkAsync(Licence("food"));
        var view = await Modules.GetAsync(); // what is not in the plan is not shown, here or on the portal
        view.Rows.Select(r => r.Module).ShouldBe([PlanFeatures.Store, PlanFeatures.Food]);
        view.HasMore.ShouldBeTrue();
        (await Should.ThrowAsync<ValidationException>(() => Modules.SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(true, true, true, false)))))
            .Message.ShouldContain("Fast food and café is not included in the Basic plan");
        await Modules.SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(true, true, false, false)));
        (await Modules.ActiveAsync()).Food.ShouldBeTrue();
    }

    [Fact]
    public async Task A_module_switched_off_on_the_portal_is_off_here_and_the_message_says_where_to_switch_it_on()
    {
        await BusinessAsync();
        await Modules.SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(true, true, true, true)));
        await LinkAsync(Licence("*") with { StoreOff = ["fastfood"] });
        (await Modules.ActiveAsync()).ShouldBe(new ActiveModules(true, true, false, true, true));
        var view = await Modules.GetAsync();
        view.HasMore.ShouldBeFalse();
        view.Rows.Single(r => r.Module == PlanFeatures.FastFood).Locked!.ShouldContain("on the portal"); // bought, so it stays in sight
        (await Should.ThrowAsync<ValidationException>(() => _app.Get<LicenceGate>().EnsureFeatureAsync(PlanFeatures.FastFood)))
            .Message.ShouldContain("Stores and modules");
        (await _app.Get<LicenceStatusHandler>().GetAsync())!.Summary.ShouldContain("Switched off for this branch: Fast food and café.");
    }

    [Fact]
    public async Task A_counter_that_was_never_asked_starts_with_what_the_owner_chose_for_the_branch_on_the_portal()
    {
        await BusinessAsync();
        await LinkAsync(Licence("*") with { StoreOff = ["fastfood", "food", "store"], StoreOn = ["gadgets"] });
        (await Modules.ActiveAsync()).ShouldBe(new ActiveModules(false, false, false, true, false, Gadgets: true));
        (await Modules.GetAsync()).Asked.ShouldBeFalse();
    }

    [Fact]
    public async Task The_portals_choice_of_carinderia_and_cafe_needs_no_answer_on_the_counter()
    {
        await BusinessAsync();
        await LinkAsync(Licence("*") with { StoreOff = ["store", "gadgets"], StoreOn = ["fastfood", "food"] });
        (await Modules.ActiveAsync()).ShouldBe(new ActiveModules(false, true, true, true, true));
        (await Food.GetSettingsAsync()).Enabled.ShouldBeTrue();
        await SellAsync(OrderType.DineIn);
        await Should.ThrowAsync<ValidationException>(() => SellAsync());
    }

    [Fact]
    public async Task The_answer_on_the_counter_goes_before_the_portals_first_choice()
    {
        await BusinessAsync();
        await Modules.SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(true, false, false, false)));
        await LinkAsync(Licence("*") with { StoreOn = ["food", "gadgets", "store"] });
        (await Modules.ActiveAsync()).ShouldBe(new ActiveModules(true, false, false, false, false));
    }

    [Fact]
    public async Task A_module_bought_until_a_date_ends_offline_too()
    {
        await BusinessAsync();
        await Modules.SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(true, false, true, false)));
        await LinkAsync(Licence("fastfood") with { ModuleEnds = new Dictionary<string, DateTimeOffset> { ["fastfood"] = _app.Clock.UtcNow.AddDays(10) } });
        (await Modules.ActiveAsync()).FastFood.ShouldBeTrue();
        _app.Clock.Advance(TimeSpan.FromDays(11));
        (await Modules.ActiveAsync()).FastFood.ShouldBeFalse();
        (await Modules.ActiveAsync()).Store.ShouldBeTrue();
    }

    [Fact]
    public async Task Carinderia_waits_for_its_open_orders_and_an_order_can_be_paid_after_the_portal_switched_it_off()
    {
        await BusinessAsync();
        await Modules.SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(true, true, false, false)));
        var order = await _app.Get<OpenOrderHandler>().SaveAsync(new SaveOpenOrderCommand(null, "Juan", OrderType.DineIn, 1, Cart(OrderType.DineIn)));
        (await Should.ThrowAsync<ValidationException>(() => Modules.SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(true, false, false, false)))))
            .Message.ShouldContain("still open");

        await LinkAsync(Licence("*") with { StoreOff = ["food"] });
        await Should.ThrowAsync<ForbiddenException>(() => _app.Get<OpenOrderHandler>().SaveAsync(new SaveOpenOrderCommand(null, "Ana", OrderType.DineIn, 1, Cart(OrderType.DineIn))));
        await _app.Get<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(order.Cart, [new TenderInput("CASH", 10)], OpenOrderId: order.Id));
        _app.Store.Sales.ShouldHaveSingleItem();
    }
}

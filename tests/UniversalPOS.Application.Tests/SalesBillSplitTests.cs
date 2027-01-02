using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Tests;

/// <summary>Sprint 08e Step 3: bill, split bill, service charge, SC/PWD for groups (pro-rata, pick items, take-out cap), cash tips.</summary>
public sealed class SalesBillSplitTests : IDisposable
{
    private const string OwnerPin = "135790";
    private const string CashierPin = "975310";

    private readonly TestApp _app = new();

    private FakeStore Store => _app.Store;
    private OpenOrderHandler Orders => _app.Get<OpenOrderHandler>();
    private CheckoutHandler Checkout => _app.Get<CheckoutHandler>();
    private TillService Till => _app.Get<TillService>();
    private FoodHandler Food => _app.Get<FoodHandler>();

    public void Dispose() => _app.Dispose();

    private Guid Unit(string code) => Store.Units.Single(u => u.Code == code).Id;

    private Guid Tax(string code) => Store.TaxCategories.Single(t => t.Code == code).Id;

    private sealed record Menu(Guid Adobo, Guid Rice, Guid IcedTea, AddOnGroup RiceGroup, FoodSettings Settings);

    private async Task<Menu> SetUpAsync(Func<FoodSettings, FoodSettings>? change = null)
    {
        var business = await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        await _app.Get<SignInHandler>().SignInWithPinAsync("owner", OwnerPin);
        await _app.Get<UserManagementHandler>().CreateAsync(new CreateUserCommand("carl", "Carl Cashier", CashierPin, null,
            [business.BranchId], [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Cashier).Id, null)]));
        var ulam = await _app.Get<CatalogSetupHandler>().SaveCategoryAsync(new SaveCategoryCommand(null, "Ulam", null));
        var products = _app.Get<ProductManagementHandler>();
        Task<Guid> Item(string sku, string name, decimal price) =>
            products.CreateAsync(new CreateProductCommand(sku, name, null, ProductType.Menu, Unit("ORDER"), Tax(DefaultTaxCategories.Vat), ulam,
                null, false, null, price));
        var adobo = await Item("ADOBO", "Pork adobo", 60m);
        var rice = await Item("RICE", "Plain rice", 15m);
        var tea = await Item("TEA", "Iced tea", 25m);
        var riceGroup = new AddOnGroup(Guid.CreateVersion7(), "Rice", 0, 1, [new("Plain rice", rice)], [adobo], []);
        var settings = new FoodSettings(true, OrderType.DineIn, null, [riceGroup]);
        settings = change?.Invoke(settings) ?? settings;
        await Food.SaveSettingsAsync(new SaveFoodSettingsCommand(settings));
        return new Menu(adobo, rice, tea, riceGroup, await Food.GetSettingsAsync());
    }

    private static CartInput Cart(OrderType type, params CartLineInput[] lines) => new(PriceMode.Auto, lines, OrderType: type);

    /// <summary>2 adobo with 2 rice, 1 iced tea = ₱175.</summary>
    private CartLineInput[] Round(Menu m) =>
    [
        new(m.Adobo, Unit("ORDER"), 2),
        new(m.Rice, Unit("ORDER"), 2, AddOnOf: 0, AddOnGroupId: m.RiceGroup.Id),
        new(m.IcedTea, Unit("ORDER"), 1),
    ];

    private static string Text(ReceiptDocument d) => string.Join("\n", ReceiptBuilder.ToText(d));

    [Fact]
    public async Task A_bundle_of_dishes_keeps_its_add_ons_and_the_ticked_dish_gets_the_senior_discount()
    {
        var m = await SetUpAsync();
        await _app.Get<ProductSalesSetupHandler>().SetPriceBreaksAsync(new SetPriceBreaksCommand(m.Adobo, Unit("ORDER"), [new(3, 150, true)]));
        CartLineInput[] lines = [new(m.IcedTea, Unit("ORDER"), 1), new(m.Adobo, Unit("ORDER"), 4), new(m.Rice, Unit("ORDER"), 4, AddOnOf: 1, AddOnGroupId: m.RiceGroup.Id)];
        (await Till.PriceAsync(Cart(OrderType.DineIn, lines))).Total.ShouldBe(295m); // 25 + 150 + 60 + 60

        lines[1] = lines[1] with { Picks = [new SpecialPick(0, 1)] };
        var special = new SpecialDiscountInput("SC", "Lola Remedios", "OSCA-111", null, null, GroupSplit.PickItems);
        var sale = await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(OrderType.DineIn, lines) with { Special = special }, [new TenderInput("CASH", 300m)]));

        sale.Total.ShouldBe(277.86m); // the one at 60: 53.57 without VAT, less 20% = 42.86
        Store.Sales.Single().Lines.Select(l => (l.Quantity.Value, l.Gross.Amount, l.ParentLineNumber)).ShouldBe([(1m, 25m, null), (3m, 150m, null), (1m, 60m, null), (4m, 60m, 2)]);
    }

    [Fact]
    public async Task The_bill_prints_the_order_and_later_prints_say_reprint()
    {
        var m = await SetUpAsync();
        var order = await Orders.SaveAsync(new SaveOpenOrderCommand(null, "Juan", OrderType.DineIn, 2, Cart(OrderType.DineIn, Round(m))));

        var first = await Orders.PrintBillAsync(new PrintBillCommand(order.Id), PaperWidth.Mm80);
        var again = await Orders.PrintBillAsync(new PrintBillCommand(order.Id), PaperWidth.Mm80);

        first.Total.ShouldBe(175m);
        var text = Text(first.Document);
        text.ShouldContain("BILL");
        text.ShouldNotContain("REPRINT");
        text.ShouldContain("ORDER #1 Juan");
        text.ShouldContain("AMOUNT DUE");
        text.ShouldContain(BillBuilder.Footer);
        text.ShouldContain("NOT VALID FOR CLAIM OF INPUT");
        Text(again.Document).ShouldContain(BillBuilder.ReprintTitle);
        again.Prints.ShouldBe(2);
        (await Orders.ListAsync()).Single().BillPrinted.ShouldBeTrue();
        Store.Sales.ShouldBeEmpty(); // a bill uses no number

        // The till keeps working with the order after the bill (its version moved on).
        await Orders.SaveAsync(new SaveOpenOrderCommand(order.Id, "Juan", OrderType.DineIn, 2, again.Order.Cart, again.Order.Version));
    }

    [Fact]
    public async Task A_split_bill_pays_part_of_the_order_and_the_last_bill_closes_it()
    {
        var m = await SetUpAsync();
        var order = await Orders.SaveAsync(new SaveOpenOrderCommand(null, "Barkada", OrderType.DineIn, 3, Cart(OrderType.DineIn, Round(m))));
        var lines = order.Cart.Lines;

        // An item without its add-on is refused; the add-on goes in the same share.
        await Should.ThrowAsync<ValidationException>(() => Checkout.CompleteAsync(new CompleteSaleCommand(order.Cart with { Lines = [lines[0] with { Quantity = 1 }] },
            [new TenderInput("CASH", 100m)], OpenOrderId: order.Id)));

        // Bill 1: one adobo with its rice.
        var bill1 = await Checkout.CompleteAsync(new CompleteSaleCommand(order.Cart with
        {
            Lines = [lines[0] with { Quantity = 1 }, lines[1] with { Quantity = 1 }],
        }, [new TenderInput("CASH", 100m)], OpenOrderId: order.Id));
        bill1.Total.ShouldBe(75m);

        var left = await Orders.GetAsync(order.Id);
        left.Cart.Lines.Select(l => l.Quantity).ShouldBe([1m, 1m, 1m]);
        left.Payments!.Single().Total.ShouldBe(75m);
        Store.OpenOrders.Single().Status.ShouldBe(OpenOrderStatus.Open);
        (await Orders.ListAsync()).Single().Paid.ShouldBe(75m);

        // Bill 2: the iced tea. Bill 3: the rest closes the order.
        await Checkout.CompleteAsync(new CompleteSaleCommand(left.Cart with { Lines = [left.Cart.Lines[2]] }, [new TenderInput("CASH", 25m)],
            OpenOrderId: order.Id));
        left = await Orders.GetAsync(order.Id);
        var bill3 = await Checkout.CompleteAsync(new CompleteSaleCommand(left.Cart, [new TenderInput("CASH", 75m)], OpenOrderId: order.Id));

        Store.Sales.Count.ShouldBe(3);
        Store.Sales.Select(s => s.InvoiceNumber).Distinct().Count().ShouldBe(3); // each bill is its own sale and number
        Store.Sales.Sum(s => s.Total.Amount).ShouldBe(175m);
        var closed = Store.OpenOrders.Single();
        closed.Status.ShouldBe(OpenOrderStatus.Paid);
        closed.SaleId.ShouldBe(bill3.SaleId);
    }

    [Fact]
    public async Task A_peso_sale_discount_is_paid_on_one_bill()
    {
        var m = await SetUpAsync();
        var order = await Orders.SaveAsync(new SaveOpenOrderCommand(null, null, OrderType.DineIn, 2,
            Cart(OrderType.DineIn, Round(m)) with { SaleDiscount = 10m }));

        await Should.ThrowAsync<ValidationException>(() => Checkout.CompleteAsync(new CompleteSaleCommand(order.Cart with { Lines = [order.Cart.Lines[2]] },
            [new TenderInput("CASH", 25m)], OpenOrderId: order.Id)));
    }

    [Fact]
    public async Task The_service_charge_is_added_for_dine_in_only_as_its_own_line()
    {
        var m = await SetUpAsync(s => s with { ServiceChargePercent = 10m });
        m.Settings.ServiceChargeProductId.ShouldNotBeNull();
        var product = Store.Products.Single(p => p.Sku == FoodHandler.ServiceChargeSku);
        product.ScPwdQualified.ShouldBeFalse();
        product.Returnable.ShouldBeFalse();

        var dineIn = await Till.PriceAsync(Cart(OrderType.DineIn, Round(m)) with { SaleDiscount = 10m, SaleDiscountPercent = true });
        dineIn.ServiceCharge.ShouldBe(15.75m); // 10 % of ₱157.50 after the 10 % sale discount
        dineIn.Total.ShouldBe(173.25m);
        dineIn.Lines.Count.ShouldBe(3); // not a cart line on the till
        (await Till.PriceAsync(Cart(OrderType.TakeOut, Round(m)))).ServiceCharge.ShouldBe(0m);

        var result = await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(OrderType.DineIn, Round(m)), [new TenderInput("CASH", 200m)]));
        result.Total.ShouldBe(192.50m);
        var sale = Store.Sales.Single();
        var line = sale.Lines.Last();
        line.PriceSource.ShouldBe(LinePriceSource.ServiceCharge);
        line.Net.Amount.ShouldBe(17.50m);
        line.Returnable.ShouldBeFalse();
        var receipt = Text(await Checkout.GetReceiptAsync(sale.Id, PaperWidth.Mm80));
        receipt.ShouldContain("Service charge 10%");

        // Turning it off and on again keeps the same product.
        await Food.SaveSettingsAsync(new SaveFoodSettingsCommand(m.Settings with { ServiceChargePercent = 0 }));
        await Food.SaveSettingsAsync(new SaveFoodSettingsCommand(m.Settings with { ServiceChargePercent = 5, ServiceChargeProductId = null }));
        Store.Products.Count(p => p.Sku == FoodHandler.ServiceChargeSku).ShouldBe(1);
        (await Food.GetSettingsAsync()).ServiceChargeProductId.ShouldBe(product.Id);
    }

    [Fact]
    public async Task A_pro_rata_group_bill_discounts_the_beneficiaries_share_only()
    {
        var m = await SetUpAsync();
        var special = new SpecialDiscountInput("SC", "Lola Remedios", "OSCA-111", Split: GroupSplit.ProRata, Diners: 4);

        var result = await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(OrderType.DineIn, Round(m)) with { Special = special },
            [new TenderInput("CASH", 200m)]));

        // ₱175 for 4 diners, 1 senior: a quarter of each item is VAT-exempt and 20 % off.
        result.Total.ShouldBe(162.50m);
        var sale = Store.Sales.Single();
        sale.SpecialDiscounts.Amount.ShouldBe(7.82m);
        sale.VatExemptions.Amount.ShouldBe(4.68m);
        sale.VatExemptSales.Amount.ShouldBe(31.25m);
        sale.VatableSales.Amount.ShouldBe(117.19m);
        sale.VatAmount.Amount.ShouldBe(14.06m);
        sale.SpecialSplit.ShouldBe(GroupSplit.ProRata);
        sale.SpecialDiners.ShouldBe(4);
        sale.Lines[0].SpecialShare.ShouldBe(0.25m);
        var person = sale.Beneficiaries.Single();
        person.SpecialDiscount.Amount.ShouldBe(7.82m);
        person.Net.Amount.ShouldBe(31.25m);
        var receipt = Text(await Checkout.GetReceiptAsync(sale.Id, PaperWidth.Mm80));
        receipt.ShouldContain("Pro-rata: 1 of 4 diners");
        receipt.ShouldContain("Signature");

        // Diners fewer than beneficiaries is refused.
        await Should.ThrowAsync<ValidationException>(() => Till.PriceAsync(Cart(OrderType.DineIn, Round(m)) with
        {
            Special = special with { Others = [new BeneficiaryInput("Lolo Jose", "OSCA-222")], Diners = 1 },
        }));
    }

    [Fact]
    public async Task Picked_items_give_each_beneficiary_their_own_part_in_the_register()
    {
        var m = await SetUpAsync();
        var special = new SpecialDiscountInput("SC", "Lola Remedios", "OSCA-111", null, [new BeneficiaryInput("Lolo Jose", "OSCA-222")], GroupSplit.PickItems);
        var lines = Round(m);
        lines[0] = lines[0] with { Picks = [new SpecialPick(0, 1), new SpecialPick(1, 1)] };
        lines[1] = lines[1] with { Picks = [new SpecialPick(0, 1), new SpecialPick(1, 1)] };
        lines[2] = lines[2] with { Picks = [new SpecialPick(0, 1)] };

        var result = await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(OrderType.DineIn, lines) with { Special = special },
            [new TenderInput("CASH", 200m)]));

        result.Total.ShouldBe(125m);
        var sale = Store.Sales.Single();
        sale.Beneficiaries.Select(b => b.Name).ShouldBe(["Lola Remedios", "Lolo Jose"]);
        sale.Beneficiaries.Select(b => b.SpecialDiscount.Amount).ShouldBe([17.86m, 13.39m]);
        sale.Beneficiaries.Sum(b => b.SpecialDiscount.Amount).ShouldBe(sale.SpecialDiscounts.Amount);
        Store.Beneficiaries.Count.ShouldBe(2);

        var day = DateOnly.FromDateTime(sale.OccurredAt.UtcDateTime);
        var register = await _app.Get<DiscountRegisterHandler>().ListAsync(day.AddDays(-1), day.AddDays(1));
        register.Select(r => r.BeneficiaryName).ShouldBe(["Lola Remedios", "Lolo Jose"]);
        register.Sum(r => r.Discount).ShouldBe(31.25m);

        // The same ID twice, or ticks without the pick-items method, are refused.
        await Should.ThrowAsync<ValidationException>(() => Till.PriceAsync(Cart(OrderType.DineIn, lines) with
        {
            Special = special with { Others = [new BeneficiaryInput("Lola again", "OSCA-111")] },
        }));
        await Should.ThrowAsync<ValidationException>(() => Till.PriceAsync(Cart(OrderType.DineIn, lines) with
        {
            Special = special with { Split = GroupSplit.None, Others = null },
        }));
    }

    [Fact]
    public async Task Take_out_SC_PWD_needs_ticked_items_up_to_the_single_meal_limit()
    {
        var m = await SetUpAsync();
        var special = new SpecialDiscountInput("SC", "Lola Remedios", "OSCA-111");

        await Should.ThrowAsync<ValidationException>(() => Till.PriceAsync(Cart(OrderType.TakeOut, Round(m)) with { Special = special }));

        var lines = Round(m);
        lines[0] = lines[0] with { Picks = [new SpecialPick(0, 2)] };
        lines[1] = lines[1] with { Picks = [new SpecialPick(0, 2)] };
        var tooMany = Cart(OrderType.TakeOut, lines) with { Special = special with { Split = GroupSplit.PickItems } };
        await Should.ThrowAsync<ValidationException>(() => Till.PriceAsync(tooMany)); // 4 items, limit 3

        lines[0] = lines[0] with { Picks = [new SpecialPick(0, 1)] };
        lines[1] = lines[1] with { Picks = [new SpecialPick(0, 1)] };
        var priced = await Till.PriceAsync(Cart(OrderType.TakeOut, lines) with { Special = special with { Split = GroupSplit.PickItems } });
        priced.SpecialDiscounts.ShouldBe(13.39m); // half of 2 adobo + 2 rice: ₱75 → ₱66.96 → 20 % off
    }

    [Fact]
    public async Task A_cash_tip_goes_in_the_drawer_and_not_in_the_sale()
    {
        var m = await SetUpAsync(s => s with { Tips = true });
        await _app.Get<ShiftHandler>().OpenAsync(new OpenShiftCommand(1000));

        var result = await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(OrderType.DineIn, Round(m)), [new TenderInput("CASH", 300m)], Tip: 20m));

        result.Total.ShouldBe(175m);
        result.Change.ShouldBe(105m); // ₱300 − ₱20 tip − ₱175
        var tip = Store.CashMovements.Single(c => c.Reason == CashReason.Tip);
        tip.Kind.ShouldBe(CashMovementKind.CashIn);
        tip.Amount.Amount.ShouldBe(20m);
        var preview = await _app.Get<ShiftHandler>().PreviewCloseAsync(new CountInput([], 0));
        preview.Expected.ShouldBe(1195m); // 1,000 float + 175 sale + 20 tip

        // A tip needs cash, and tips switched on.
        await Should.ThrowAsync<ValidationException>(() => Checkout.CompleteAsync(new CompleteSaleCommand(Cart(OrderType.DineIn, Round(m)),
            [new TenderInput("GCASH", 175m, "REF1")], Tip: 20m)));
        await Food.SaveSettingsAsync(new SaveFoodSettingsCommand(m.Settings with { Tips = false }));
        await Should.ThrowAsync<ValidationException>(() => Checkout.CompleteAsync(new CompleteSaleCommand(Cart(OrderType.DineIn, Round(m)),
            [new TenderInput("CASH", 300m)], Tip: 20m)));
    }
}

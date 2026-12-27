using System.Text.RegularExpressions;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Tests;

public sealed partial class SalesTests : IDisposable
{
    private const string OwnerPin = "135790";
    private const string ManagerPin = "246801";
    private const string CashierPin = "975310";

    private readonly TestApp _app = new();
    private Guid _branchId;

    private FakeStore Store => _app.Store;
    private SignInHandler SignIn => _app.Get<SignInHandler>();
    private ProductManagementHandler Products => _app.Get<ProductManagementHandler>();
    private TillService Till => _app.Get<TillService>();
    private CheckoutHandler Checkout => _app.Get<CheckoutHandler>();
    private SalesQueries Queries => _app.Get<SalesQueries>();
    private ProductSalesSetupHandler Setup => _app.Get<ProductSalesSetupHandler>();

    public void Dispose() => _app.Dispose();

    private Guid Unit(string code) => Store.Units.Single(u => u.Code == code).Id;

    private Guid Tax(string code) => Store.TaxCategories.Single(t => t.Code == code).Id;

    private decimal OnHand(Guid productId) => Store.Balances.SingleOrDefault(b => b.ProductId == productId && b.BranchId == _branchId)?.OnHand.Value ?? 0m;

    private async Task SetUpAsync()
    {
        var business = await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand());
        _branchId = business.BranchId;
        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        var users = _app.Get<UserManagementHandler>();
        await users.CreateAsync(new CreateUserCommand("mara", "Mara Manager", ManagerPin, null,
            [business.BranchId], [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Manager).Id, business.BranchId)]));
        await users.CreateAsync(new CreateUserCommand("carl", "Carl Cashier", CashierPin, null,
            [business.BranchId], [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Cashier).Id, null)]));
    }

    /// <summary>Rice: ₱50/KG, ₱1,200/SACK (25 KG), 10+ sacks ₱1,150, 50+ sacks ₱1,120; 20 sacks delivered at ₱1,000.</summary>
    private async Task<Guid> RiceAsync()
    {
        var id = await Products.CreateAsync(new CreateProductCommand("RICE", "Sinandomeng", null, ProductType.Stock, Unit("KG"),
            Tax(DefaultTaxCategories.VatExempt), null, null, false, "4800000000019", 50m));
        await Products.AddPackSizeAsync(new AddPackSizeCommand(id, Unit("SACK"), 25m));
        await _app.Get<PriceManagementHandler>().SetPriceAsync(new SetPriceCommand(id, Unit("SACK"), 1200m));
        await Setup.SetPriceBreaksAsync(new SetPriceBreaksCommand(id, Unit("SACK"), [new(10, 1150), new(50, 1120)]));
        await Deliver(id, Unit("SACK"), 20, 1000m);
        return id;
    }

    private async Task<Guid> CokeAsync(bool allowOverride = false)
    {
        var id = await Products.CreateAsync(new CreateProductCommand("COKE", "Coke 1.5L", null, ProductType.Stock, Unit("PC"),
            Tax(DefaultTaxCategories.Vat), null, null, allowOverride, null, 112m));
        await Deliver(id, Unit("PC"), 10, 80m);
        return id;
    }

    private async Task Deliver(Guid productId, Guid unitId, decimal qty, decimal cost)
    {
        var inventory = _app.Get<InventoryHandler>();
        await inventory.SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, "Supplier", null, null, null,
            [new StockLineInput(productId, unitId, qty, cost)], Post: true));
    }

    private static CartInput Cart(params CartLineInput[] lines) => new(PriceMode.Auto, lines);

    private static TenderInput Cash(decimal amount) => new("CASH", amount);

    [Fact]
    public async Task The_sale_on_screen_shows_the_full_product_name_and_the_receipt_keeps_the_receipt_name()
    {
        await SetUpAsync();
        var id = await Products.CreateAsync(new CreateProductCommand("SARD", "555 Fried Sardines Hot & Spicy 155g", "555 Sardines Hot", ProductType.Stock, Unit("PC"),
            Tax(DefaultTaxCategories.Vat), null, null, false, null, 24.50m));

        var line = (await Till.PriceAsync(Cart(new CartLineInput(id, Unit("PC"), 1)))).Lines[0];

        line.ScreenName.ShouldBe("555 Fried Sardines Hot & Spicy 155g");
        line.Name.ShouldBe("555 Sardines Hot");
    }

    [Fact]
    public async Task Selling_rice_by_the_kilo_writes_the_sale_stock_movement_outbox_and_audit_together()
    {
        await SetUpAsync();
        var rice = await RiceAsync();
        Store.Outbox.Clear();
        Store.Audit.Clear();

        var result = await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(rice, Unit("KG"), 2.5m)), [Cash(200)]));

        result.Number.ShouldStartWith("SAL-");
        result.Total.ShouldBe(125m);
        result.Change.ShouldBe(75m);
        result.PaidWithCash.ShouldBeTrue();
        OnHand(rice).ShouldBe(497.5m);
        var sale = Store.Sales.Single();
        sale.VatExemptSales.Amount.ShouldBe(125m);
        sale.VatAmount.Amount.ShouldBe(0m);
        sale.Lines.Single().CostAmount.Amount.ShouldBe(100m); // 2.5 KG × ₱40
        var movement = Store.Movements.Single(m => m.DocumentId == sale.Id);
        movement.Type.ShouldBe(StockMovementType.Sale);
        movement.QuantityDelta.Value.ShouldBe(-2.5m);
        Store.Outbox.ShouldContain(o => o.EventType == SalesEvents.SaleCompleted && o.AggregateId == sale.Id);
        Store.Audit.ShouldContain(a => a.Action == "sale.completed" && a.EntityId == sale.Id);
    }

    [Fact]
    public async Task Auto_applies_the_sack_break_at_the_threshold_and_wholesale_all_applies_it_to_every_line()
    {
        await SetUpAsync();
        var rice = await RiceAsync();

        var nine = await Till.PriceAsync(Cart(new CartLineInput(rice, Unit("SACK"), 9)));
        var ten = await Till.PriceAsync(Cart(new CartLineInput(rice, Unit("SACK"), 10)));
        var wholesale = await Till.PriceAsync(new CartInput(PriceMode.WholesaleAll, [new CartLineInput(rice, Unit("SACK"), 1)]));

        nine.Lines[0].UnitPrice.ShouldBe(1200m);
        nine.Lines[0].PriceSource.ShouldBe(LinePriceSource.Retail);
        ten.Lines[0].UnitPrice.ShouldBe(1150m);
        ten.Lines[0].PriceSource.ShouldBe(LinePriceSource.Break);
        ten.Total.ShouldBe(11500m);
        wholesale.Lines[0].UnitPrice.ShouldBe(1150m);
        wholesale.Lines[0].PriceSource.ShouldBe(LinePriceSource.WholesaleAll);
        ten.Lines[0].BreakHint.ShouldBe("10+ ₱1,150 · 50+ ₱1,120");
    }

    [Fact]
    public async Task Peso_amount_entry_gives_the_kilos_rounded_to_the_unit_decimals()
    {
        await SetUpAsync();
        var rice = await RiceAsync();
        _app.Clock.Advance(TimeSpan.FromMinutes(1));
        await _app.Get<PriceManagementHandler>().SetPriceAsync(new SetPriceCommand(rice, Unit("KG"), 48m));

        var qty = await Till.QuantityForAmountAsync(rice, Unit("KG"), 100m);

        qty.ShouldBe(2.083m);
        (await Till.PriceAsync(Cart(new CartLineInput(rice, Unit("KG"), qty, Amount: 100m)))).Total.ShouldBe(99.98m);
        await Should.ThrowAsync<ValidationException>(() => Till.QuantityForAmountAsync(rice, Unit("SACK"), 100m));
    }

    [Fact]
    public async Task Whole_units_refuse_decimals()
    {
        await SetUpAsync();
        var coke = await CokeAsync();

        (await Should.ThrowAsync<ValidationException>(() => Till.PriceAsync(Cart(new CartLineInput(coke, Unit("PC"), 1.5m)))))
            .Message.ShouldContain("whole numbers");
    }

    [Fact]
    public async Task Cashier_discounts_up_to_the_limit_are_fine_and_above_it_need_a_manager()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);

        await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 1, Discount: 10, DiscountPercent: true)),
            [Cash(100.80m)]));
        var over = new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 1, Discount: 20)), [Cash(92)]);
        var ex = await Should.ThrowAsync<ApprovalRequiredException>(() => Checkout.CompleteAsync(over));
        ex.Permission.ShouldBe(Permissions.SalesDiscountOverLimit);

        var grant = await _app.Get<ApprovalService>().ApproveAsync(Permissions.SalesDiscountOverLimit, "mara", ManagerPin);
        await Checkout.CompleteAsync(over with { ApprovalId = grant.Id });

        var mara = Store.Users.Single(u => u.Username == "mara").Id;
        Store.Sales.Last().ApprovedBy.ShouldBe(mara);
        Store.Sales.Last().LineDiscounts.Amount.ShouldBe(20m);
        Store.Sales.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Price_override_only_on_products_that_allow_it_and_cashiers_need_approval()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        await Should.ThrowAsync<ValidationException>(() =>
            Till.PriceAsync(Cart(new CartLineInput(coke, Unit("PC"), 1, OverridePrice: 100))));

        var loose = await Products.CreateAsync(new CreateProductCommand("FEED", "Feeds loose", null, ProductType.NonStock, Unit("KG"),
            Tax(DefaultTaxCategories.Vat), null, null, true, null, 40m));
        await SignIn.SignInWithPinAsync("carl", CashierPin);
        var command = new CompleteSaleCommand(Cart(new CartLineInput(loose, Unit("KG"), 1, OverridePrice: 38)), [Cash(38)]);

        (await Should.ThrowAsync<ApprovalRequiredException>(() => Checkout.CompleteAsync(command))).Permission.ShouldBe(Permissions.SalesPriceOverride);
        var grant = await _app.Get<ApprovalService>().ApproveAsync(Permissions.SalesPriceOverride, "mara", ManagerPin);
        await Checkout.CompleteAsync(command with { ApprovalId = grant.Id });

        var line = Store.Sales.Single().Lines.Single();
        line.PriceSource.ShouldBe(LinePriceSource.Override);
        line.ListPrice.Amount.ShouldBe(40m);
        line.UnitPrice.Amount.ShouldBe(38m);
        line.TracksStock.ShouldBeFalse();
        Store.Movements.ShouldNotContain(m => m.ProductId == loose);
    }

    [Fact]
    public async Task Split_cash_and_gcash_needs_the_reference_and_gives_change_from_cash()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        var cart = Cart(new CartLineInput(coke, Unit("PC"), 3)); // 336

        (await Should.ThrowAsync<ValidationException>(() =>
            Checkout.CompleteAsync(new CompleteSaleCommand(cart, [new TenderInput("GCASH", 200), Cash(200)])))).Message.ShouldContain("reference");
        var result = await Checkout.CompleteAsync(new CompleteSaleCommand(cart, [new TenderInput("GCASH", 200, "1234 567"), Cash(200)]));

        result.Change.ShouldBe(64m);
        var payments = Store.Sales.Single().Payments;
        payments.Select(p => (p.MethodCode, p.Amount.Amount)).ShouldBe([("GCASH", 200m), ("CASH", 136m)]);
        payments[0].Reference.ShouldBe("1234 567");
    }

    [Fact]
    public async Task Selling_more_than_on_hand_is_allowed_with_a_warning()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        var cart = Cart(new CartLineInput(coke, Unit("PC"), 12));

        (await Till.PriceAsync(cart)).Lines[0].StockWarning.ShouldBe("Only 10 PC on hand");
        await Checkout.CompleteAsync(new CompleteSaleCommand(cart, [Cash(2000)]));

        OnHand(coke).ShouldBe(-2m);
    }

    [Fact]
    public async Task A_same_day_void_puts_the_stock_back_and_leaves_the_sale_as_it_was()
    {
        await SetUpAsync();
        var rice = await RiceAsync();
        var sale = await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(rice, Unit("SACK"), 2)), [Cash(2400)]));
        OnHand(rice).ShouldBe(450m);
        await SignIn.SignInWithPinAsync("carl", CashierPin);

        await Should.ThrowAsync<ApprovalRequiredException>(() => Checkout.VoidAsync(new VoidSaleCommand(sale.SaleId, "Wrong item")));
        var grant = await _app.Get<ApprovalService>().ApproveAsync(Permissions.SalesVoid, "mara", ManagerPin);
        var number = await Checkout.VoidAsync(new VoidSaleCommand(sale.SaleId, "Wrong item", grant.Id));

        number.ShouldBe("0000000001");
        Store.SaleVoids.Single().Number.ShouldStartWith("VOD-");
        OnHand(rice).ShouldBe(500m);
        var s = Store.Sales.Single();
        s.Status.ShouldBe(SaleStatus.Voided);
        s.Total.Amount.ShouldBe(2400m);
        Store.SaleVoids.Single().SaleNumber.ShouldBe(sale.Number);
        Store.Movements.Count(m => m.ReversalOfId is not null && m.Type == StockMovementType.Sale).ShouldBe(1);
        Store.Outbox.ShouldContain(o => o.EventType == SalesEvents.SaleVoided);

        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        (await Should.ThrowAsync<ValidationException>(() => Checkout.VoidAsync(new VoidSaleCommand(sale.SaleId, "Again"))))
            .Message.ShouldContain("already voided");
    }

    [Fact]
    public async Task Yesterdays_sales_cannot_be_voided()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        var sale = await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 1)), [Cash(112)]));
        _app.Clock.Advance(TimeSpan.FromDays(1));

        (await Should.ThrowAsync<ValidationException>(() => Checkout.VoidAsync(new VoidSaleCommand(sale.SaleId, "Late"))))
            .Message.ShouldContain("today");
        (await Queries.GetAsync(sale.SaleId)).CanVoidToday.ShouldBeFalse();
    }

    [Fact]
    public async Task Held_carts_resume_on_the_same_device_and_leave_the_list()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        var cart = Cart(new CartLineInput(coke, Unit("PC"), 2)) with { CustomerName = "Aling Nena" };

        var id = await Checkout.HoldAsync(new HoldCartCommand(cart));
        var held = await Checkout.ListHeldAsync();

        held.Single().Label.ShouldBe("Aling Nena");
        held.Single().LineCount.ShouldBe(1);
        var resumed = await Checkout.ResumeAsync(id);
        resumed.Lines.Single().Quantity.ShouldBe(2m);
        resumed.CustomerName.ShouldBe("Aling Nena");
        (await Checkout.ListHeldAsync()).ShouldBeEmpty();
        OnHand(coke).ShouldBe(10m);
    }

    [Fact]
    public async Task Receipts_carry_the_not_registered_header_and_reprints_are_marked_and_need_approval()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        var sale = await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 2)), [Cash(500)]));

        var receipt = ReceiptBuilder.ToText(await Checkout.GetReceiptAsync(sale.SaleId, PaperWidth.Mm58));
        var text = string.Join('\n', receipt);
        receipt.ShouldAllBe(l => l.Length <= 32);
        text.ShouldContain("NOT AN INVOICE");
        text.ShouldContain(sale.Number);
        text.ShouldContain("224.00");
        text.ShouldContain("276.00"); // change
        text.ShouldContain("24.00");  // VAT of 224
        text.ShouldNotContain("REPRINT");
        Forbidden().IsMatch(text.Replace("NOT AN INVOICE", string.Empty, StringComparison.Ordinal)).ShouldBeFalse();

        await SignIn.SignInWithPinAsync("carl", CashierPin);
        await Should.ThrowAsync<ApprovalRequiredException>(() => Checkout.ReprintAsync(sale.SaleId, PaperWidth.Mm80));
        var grant = await _app.Get<ApprovalService>().ApproveAsync(Permissions.SalesReprint, "mara", ManagerPin);
        var reprint = ReceiptBuilder.ToText(await Checkout.ReprintAsync(sale.SaleId, PaperWidth.Mm80, grant.Id));

        reprint.ShouldAllBe(l => l.Length <= 48);
        string.Join('\n', reprint).ShouldContain("REPRINT");
        Store.Audit.ShouldContain(a => a.Action == "sale.reprinted");
    }

    [Fact]
    public async Task Cashiers_see_their_own_sales_and_managers_see_all_with_totals_by_method()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 1)), [Cash(112)]));
        await SignIn.SignInWithPinAsync("carl", CashierPin);
        await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 2)), [new TenderInput("GCASH", 224, "X1")]));

        var mine = await Queries.ListDayAsync();
        mine.AllUsers.ShouldBeFalse();
        mine.Rows.Single().Total.ShouldBe(224m);

        await SignIn.SignInWithPinAsync("mara", ManagerPin);
        var all = await Queries.ListDayAsync();
        all.AllUsers.ShouldBeTrue();
        all.Count.ShouldBe(2);
        all.Total.ShouldBe(336m);
        all.ByMethod.Select(m => (m.MethodCode, m.Amount)).ShouldBe([("GCASH", 224m), ("CASH", 112m)]);
    }

    [Fact]
    public async Task Price_breaks_are_replaced_append_only_and_must_get_cheaper()
    {
        await SetUpAsync();
        var rice = await RiceAsync();
        var rows = Store.PriceBreaks.Count;

        await Should.ThrowAsync<ValidationException>(() =>
            Setup.SetPriceBreaksAsync(new SetPriceBreaksCommand(rice, Unit("SACK"), [new(10, 1150), new(20, 1160)])));
        _app.Clock.Advance(TimeSpan.FromMinutes(1));
        await Setup.SetPriceBreaksAsync(new SetPriceBreaksCommand(rice, Unit("SACK"), [new(10, 1140)]));

        Store.PriceBreaks.Count.ShouldBe(rows + 2); // 10 changed, 50 removed
        var now = (await Setup.GetPriceBreaksAsync(rice)).Single(u => u.UnitCode == "SACK").Breaks;
        now.ShouldBe([new PriceBreakInput(10, 1140)]);
    }

    [Fact]
    public async Task Tiles_show_price_stock_and_the_sack_break()
    {
        await SetUpAsync();
        var rice = await RiceAsync();

        var tile = (await Till.ListTilesAsync("sinan", null)).Single();

        tile.ProductId.ShouldBe(rice);
        tile.Price.ShouldBe(50m);
        tile.OnHandText.ShouldBe("500 KG");
        tile.BreakHint.ShouldBe("SACK 10+ ₱1,150 · 50+ ₱1,120");
        tile.AllowsDecimals.ShouldBeTrue();
        (await Till.ScanAsync("4800000000019")).ShouldBe((rice, Unit("KG")));
    }

    [GeneratedRegex(@"invoice|official\s+receipt", RegexOptions.IgnoreCase)]
    private static partial Regex Forbidden();
}

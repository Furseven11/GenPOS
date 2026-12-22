using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Licensing;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Tests;

/// <summary>Computers and gadgets (docs/SPRINT-14.md) from the delivery to the claim, on one device.</summary>
public sealed class GadgetTests : IDisposable
{
    private readonly TestApp _app = new();
    private Guid _branch;
    private Guid _gpu;
    private Guid _ram;
    private Guid _phone;

    private FakeStore Store => _app.Store;
    private Guid Pc => Store.Units.Single(u => u.Code == "PC").Id;

    public void Dispose() => _app.Dispose();

    /// <summary>Two graphics cards with serials (₱20,000), ten RAM sticks without (₱1,000), one dual-SIM phone (₱10,000).</summary>
    private async Task SetUpAsync(bool module = true)
    {
        _branch = (await _app.Get<CreateLocalBusinessHandler>().HandleAsync(CreateLocalBusinessTests.ValidCommand())).BranchId;
        await SignIn("owner", "135790");
        if (module)
        {
            await _app.Get<StoreModulesHandler>().SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(true, false, false, false, Gadgets: true)));
        }

        var users = _app.Get<UserManagementHandler>();
        await users.CreateAsync(new CreateUserCommand("mara", "Mara Manager", "246801", null, [_branch],
            [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Manager).Id, _branch)]));
        await users.CreateAsync(new CreateUserCommand("carl", "Carl Cashier", "975310", null, [_branch],
            [new RoleAssignmentInput(Store.Roles.Single(r => r.Code == SystemRoles.Cashier).Id, null)]));
        _gpu = await ProductAsync("GPU", "RTX 4060", 20000m, SerialTracking.Serial, 30, 12);
        _ram = await ProductAsync("RAM", "8GB DDR5", 1000m, SerialTracking.None, null, null);
        _phone = await ProductAsync("PHONE", "Phone X", 10000m, SerialTracking.DualImei, 7, 12);
        await DeliverAsync(new StockLineInput(_gpu, Pc, 2m, 15000m, Serials: ["gpu-001", "GPU-002"]), new StockLineInput(_ram, Pc, 10m, 700m),
            new StockLineInput(_phone, Pc, 1m, 8000m, Serials: ["490154203237518|356938035643809"]));
    }

    private static string Text(ReceiptDocument d) => string.Join("\n", ReceiptBuilder.ToText(d));

    private Task SignIn(string user, string pin) => _app.Get<SignInHandler>().SignInWithPinAsync(user, pin);

    private async Task<Guid> ProductAsync(string sku, string name, decimal price, SerialTracking serials, int? days, int? months)
    {
        var products = _app.Get<ProductManagementHandler>();
        var id = await products.CreateAsync(new CreateProductCommand(sku, name, null, ProductType.Stock, Pc,
            Store.TaxCategories.Single(t => t.Code == DefaultTaxCategories.Vat).Id, null, null, false, null, price));
        await products.SetGadgetAsync(new SetProductGadgetCommand(id, serials, "8 GB", days, months, days is null ? null : WarrantyBy.Store));
        return id;
    }

    private Task DeliverAsync(params StockLineInput[] lines) => _app.Get<InventoryHandler>().SaveAsync(
        new EditStockDocumentCommand(null, StockDocumentType.Delivery, "PC Supplier", null, null, null, lines, Post: true));

    private SerialUnit Unit(string serial) => Store.Serials.Single(u => u.Serial == serial);

    private decimal OnHand(Guid product) => Store.Balances.Single(b => b.ProductId == product && b.BranchId == _branch).OnHand.Value;

    private CartLineInput Gpu(params string[] serials) => new(_gpu, Pc, serials.Length, Serials: serials);

    private Task<CompleteSaleResult> SellAsync(CartInput cart, params TenderInput[] tenders) =>
        _app.Get<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(cart, tenders));

    private Task<CompleteSaleResult> SellGpuAsync(string serial = "GPU-001") =>
        SellAsync(new CartInput(PriceMode.Auto, [Gpu(serial)]), new TenderInput("CASH", 20000m));

    private async Task<Guid> ApproveAsync(string permission) =>
        (await _app.Get<ApprovalService>().ApproveAsync(permission, "mara", "246801")).Id;

    [Fact]
    public async Task A_unit_is_followed_from_the_supplier_to_the_customer()
    {
        await SetUpAsync();
        Unit("GPU-001").State.ShouldBe(SerialState.InStock);
        Unit("GPU-001").SupplierName.ShouldBe("PC Supplier");

        var scanned = (await _app.Get<TillService>().ScanSerialAsync("gpu-001"))!.Value;
        scanned.ProductId.ShouldBe(_gpu);
        var sale = await SellGpuAsync();

        var unit = Unit("GPU-001");
        (unit.State, unit.SaleNumber, unit.NeedsCheck).ShouldBe((SerialState.Sold, sale.Number, false));
        Store.Sales.Single().Lines.Single().Serials.ShouldBe(["GPU-001"]);
        Store.Outbox.Count(o => o.EventType == "gadgets.serials").ShouldBeGreaterThan(0);
        var view = (await _app.Get<SerialHandler>().FindAsync("gpu-001")).Single();
        view.WarrantyCovers.ShouldBeTrue();
        view.Steps.Count.ShouldBe(2);
        (await _app.Get<SerialHandler>().GapsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_receipt_shows_the_serial_and_the_warranty()
    {
        await SetUpAsync();
        var sale = await SellGpuAsync();
        var text = Text(await _app.Get<CheckoutHandler>().GetReceiptAsync(sale.SaleId, PaperWidth.Mm80));
        text.ShouldContain("SN: GPU-001");
        text.ShouldContain("30 days replacement");
    }

    [Fact]
    public async Task Each_unit_needs_a_free_serial_and_an_unknown_one_still_sells()
    {
        await SetUpAsync();
        await Should.ThrowAsync<ValidationException>(() => SellAsync(new CartInput(PriceMode.Auto, [new CartLineInput(_gpu, Pc, 1)]), new TenderInput("CASH", 20000m)));
        await Should.ThrowAsync<ValidationException>(() => SellAsync(new CartInput(PriceMode.Auto, [Gpu("GPU-001"), Gpu("gpu-001")]), new TenderInput("CASH", 40000m)));
        await SellGpuAsync();
        (await Should.ThrowAsync<ValidationException>(() => SellGpuAsync())).Message.ShouldContain("GPU-001");

        await SellGpuAsync("NEVER-SCANNED");
        Unit("NEVER-SCANNED").NeedsCheck.ShouldBeTrue();
        (await _app.Get<SerialHandler>().ListAsync(null, toCheck: true)).Single().Serial.ShouldBe("NEVER-SCANNED");
        await _app.Get<SerialHandler>().CheckAsync(new CheckSerialCommand(Unit("NEVER-SCANNED").Id));
        Unit("NEVER-SCANNED").NeedsCheck.ShouldBeFalse();
    }

    [Fact]
    public async Task A_phone_is_found_by_either_imei_and_a_wrong_imei_is_refused()
    {
        await SetUpAsync();
        (await _app.Get<TillService>().ScanSerialAsync("356938035643809"))!.Value.ProductId.ShouldBe(_phone);
        await Should.ThrowAsync<ValidationException>(() => DeliverAsync(new StockLineInput(_phone, Pc, 1m, 8000m, Serials: ["490154203237519|356938035643809"])));
    }

    [Fact]
    public async Task Voiding_the_sale_brings_the_unit_back()
    {
        await SetUpAsync();
        var sale = await SellGpuAsync();
        await _app.Get<CheckoutHandler>().VoidAsync(new VoidSaleCommand(sale.SaleId, "Wrong item"));
        Unit("GPU-001").State.ShouldBe(SerialState.InStock);
        OnHand(_gpu).ShouldBe(2m);
    }

    [Fact]
    public async Task Nothing_changes_for_a_store_that_does_not_sell_gadgets()
    {
        await SetUpAsync(module: false);
        await SellAsync(new CartInput(PriceMode.Auto, [new CartLineInput(_gpu, Pc, 1)]), new TenderInput("CASH", 20000m));
        Store.Sales.Single().Lines.Single().Serials.ShouldBeEmpty();
        await Should.ThrowAsync<ValidationException>(() => _app.Get<JobHandler>().OpenAsync(new OpenJobCommand(JobKind.Repair, "Ana", null, "Laptop", null, "No power", null)));
    }

    [Fact]
    public async Task A_replacement_needs_a_manager_and_keeps_the_first_warranty()
    {
        await SetUpAsync();
        var sale = await SellGpuAsync();
        var until = Unit("GPU-001").WarrantyUntil;
        _app.Clock.Advance(TimeSpan.FromDays(5));
        await SignIn("carl", "975310");
        var jobs = _app.Get<JobHandler>();
        var job = await jobs.OpenAsync(new OpenJobCommand(JobKind.Claim, "Ana Cruz", "0917", "RTX 4060", "GPU-001", "No display", "Box", SaleNumber: sale.Number));
        Unit("GPU-001").State.ShouldBe(SerialState.InService);
        (await jobs.GetAsync(job)).CanReplaceNow.ShouldBeTrue();

        var swap = new SwapUnitCommand(job, "GPU-002");
        (await Should.ThrowAsync<ApprovalRequiredException>(() => jobs.SwapAsync(swap))).Permission.ShouldBe(Permissions.JobsReplace);
        await jobs.SwapAsync(swap with { ApprovalId = await ApproveAsync(Permissions.JobsReplace) });

        var given = Unit("GPU-002");
        (given.State, given.WarrantyUntil).ShouldBe((SerialState.Sold, until));
        Store.Movements.Last().Type.ShouldBe(StockMovementType.WarrantyOut);
        OnHand(_gpu).ShouldBe(0m);
        Store.Jobs.Single().UnitOpen.ShouldBeTrue();
        Store.Sales.Count.ShouldBe(1);

        await jobs.SettleAsync(new SettleSwapCommand(job, SwapOutcome.Repaired, ApprovalId: await ApproveAsync(Permissions.JobsReplace)));
        OnHand(_gpu).ShouldBe(1m);
        Unit("GPU-001").State.ShouldBe(SerialState.InStock);
        Store.Jobs.Single().UnitOpen.ShouldBeFalse();
    }

    [Fact]
    public async Task A_repair_is_billed_at_the_till_and_released_with_its_sale()
    {
        await SetUpAsync();
        var jobs = _app.Get<JobHandler>();
        var labor = await _app.Get<GadgetSettingsHandler>().LaborAsync();
        var job = await jobs.OpenAsync(new OpenJobCommand(JobKind.Repair, "Ben", null, "Old laptop", "XYZ", "Slow", null));
        await jobs.StepAsync(new JobStepCommand(job, JobEntryType.Checking));
        await jobs.SetLinesAsync(new JobLinesCommand(job, [new AgreedLineInput(_ram, Pc, 1m), new AgreedLineInput(labor.ProductId, labor.UnitId, 1m, 500m)]));
        await jobs.StepAsync(new JobStepCommand(job, JobEntryType.Ready));
        await Should.ThrowAsync<ValidationException>(() => jobs.ReleaseAsync(job));

        var cart = new CartInput(PriceMode.Auto, await jobs.CartAsync(job), JobOrderId: job);
        (await _app.Get<TillService>().PriceAsync(cart)).Total.ShouldBe(1500m);
        var sale = await SellAsync(cart, new TenderInput("CASH", 1500m));
        var done = Store.Jobs.Single();
        (done.Status, done.BillNumber).ShouldBe((JobStatus.Released, sale.Number));

        await _app.Get<CheckoutHandler>().VoidAsync(new VoidSaleCommand(sale.SaleId, "Wrong amount"));
        Store.Jobs.Single().Status.ShouldBe(JobStatus.Ready);
    }

    [Fact]
    public async Task A_quotation_keeps_its_price_until_its_date()
    {
        await SetUpAsync();
        var quotes = _app.Get<QuotationHandler>();
        var today = new DateOnly(2026, 12, 12);
        var id = await quotes.SaveAsync(new SaveQuotationCommand(null, false, "Gaming PC", null, "Ana", null, today.AddDays(7), null,
            [new AgreedLineInput(_gpu, Pc, 1m, Slot: "GPU"), new AgreedLineInput(_ram, Pc, 2m, Slot: "RAM")]));
        _app.Clock.Advance(TimeSpan.FromDays(1));
        await _app.Get<PriceManagementHandler>().SetPriceAsync(new SetPriceCommand(_ram, Pc, 1300m));

        var lines = (await quotes.CartAsync(id)).Select(l => l.ProductId == _gpu ? l with { Serials = ["GPU-001"] } : l).ToList();
        var cart = new CartInput(PriceMode.Auto, lines, QuotationId: id);
        (await _app.Get<TillService>().PriceAsync(cart)).Total.ShouldBe(22000m);
        await SellAsync(cart, new TenderInput("CASH", 22000m));
        Store.Quotations.Single().Status.ShouldBe(QuotationStatus.Sold);

        var copy = await quotes.CopyAsync(id, asPackage: false);
        Store.Quotations.Single(q => q.Id == copy).Status.ShouldBe(QuotationStatus.Open);
        _app.Clock.Advance(TimeSpan.FromDays(40));
        (await quotes.GetAsync(copy)).PricesHold.ShouldBeFalse();
        Text(await quotes.PrintAsync(copy, PaperWidth.Mm80)).ShouldContain("QTN-");
    }

    [Fact]
    public async Task A_deposit_sets_the_unit_aside_and_is_used_at_pick_up()
    {
        await SetUpAsync();
        var handler = _app.Get<ReservationHandler>();
        var result = await handler.CreateAsync(new CreateReservationCommand(false, null, "Ana", "0917", [new AgreedLineInput(_gpu, Pc, 1m, Serials: ["GPU-001"])],
            null, null, new DepositInput(5000m, "CASH", 5000m)));
        Unit("GPU-001").State.ShouldBe(SerialState.SetAside);
        result.OpenDrawer.ShouldBeTrue();
        Store.Sales.ShouldBeEmpty();
        (await Should.ThrowAsync<ValidationException>(() => SellGpuAsync())).Message.ShouldContain("GPU-001");

        var lines = await handler.CartAsync(result.ReservationId);
        var cart = new CartInput(PriceMode.Auto, lines, ReservationId: result.ReservationId);
        (await _app.Get<TillService>().PriceAsync(cart)).DepositHeld.ShouldBe(5000m);
        await Should.ThrowAsync<ValidationException>(() => SellAsync(cart, new TenderInput("CASH", 20000m)));
        var sale = await SellAsync(cart, new TenderInput(PaymentMethodSetting.DepositCode, 5000m), new TenderInput("CASH", 15000m));

        var r = Store.Reservations.Single();
        (r.Status, r.Balance.Amount, r.SaleNumber).ShouldBe((ReservationStatus.PickedUp, 0m, sale.Number));
        Unit("GPU-001").State.ShouldBe(SerialState.Sold);
        Store.Sales.Single().Total.Amount.ShouldBe(20000m);
    }

    [Fact]
    public async Task Giving_a_deposit_back_needs_a_manager_and_frees_the_unit()
    {
        await SetUpAsync();
        await SignIn("carl", "975310");
        var handler = _app.Get<ReservationHandler>();
        var r = await handler.CreateAsync(new CreateReservationCommand(false, null, "Ana", null, [new AgreedLineInput(_gpu, Pc, 1m, Serials: ["GPU-001"])],
            null, null, new DepositInput(5000m, "CASH", 5000m)));
        var back = new GiveBackCommand(r.ReservationId, 4000m, "CASH", "Changed mind", Cancel: true);
        (await Should.ThrowAsync<ApprovalRequiredException>(() => handler.GiveBackAsync(back))).Permission.ShouldBe(Permissions.ReservationsRefund);
        await handler.GiveBackAsync(back with { ApprovalId = await ApproveAsync(Permissions.ReservationsRefund) });

        var done = Store.Reservations.Single();
        (done.Status, done.Kept.Amount, done.Balance.Amount).ShouldBe((ReservationStatus.Cancelled, 1000m, 0m));
        Unit("GPU-001").State.ShouldBe(SerialState.InStock);
    }

    [Fact]
    public async Task An_installment_is_owed_by_the_lender_until_it_pays()
    {
        await SetUpAsync();
        await Should.ThrowAsync<ValidationException>(() => SellAsync(new CartInput(PriceMode.Auto, [Gpu("GPU-001")]),
            new TenderInput(PaymentMethodSetting.InstallmentCode, 20000m)));
        var sale = await SellAsync(new CartInput(PriceMode.Auto, [Gpu("GPU-001")]), new TenderInput("CASH", 2000m),
            new TenderInput(PaymentMethodSetting.InstallmentCode, 18000m, Installment: new InstallmentInput("Home Credit", 12, "AP123")));

        var handler = _app.Get<InstallmentHandler>();
        var row = (await handler.ListAsync()).Rows.Single();
        (row.Lender, row.Balance, row.SaleNumber).ShouldBe(("Home Credit", 18000m, sale.Number));
        await handler.RecordPaidAsync(new LenderPaidCommand(row.Id, 18000m, 540m, "TRX-1", null));
        (await handler.ListAsync()).Owed.ShouldBe(0m);
        var paid = (await handler.ListAsync(owedOnly: false)).Rows.Single();
        paid.Fees.ShouldBe(540m);
        await handler.UndoAsync(row.Id, paid.Steps.Single(s => s.CanUndo).Id, "Wrong sale");
        (await handler.ListAsync()).Owed.ShouldBe(18000m);
    }

    [Fact]
    public async Task Returning_one_of_two_units_asks_which_one()
    {
        await SetUpAsync();
        var sale = await SellAsync(new CartInput(PriceMode.Auto, [Gpu("GPU-001", "GPU-002")]), new TenderInput("CASH", 40000m));
        var returns = _app.Get<ReturnHandler>();
        var command = new ReturnSaleCommand(sale.SaleId, [new ReturnLineInput(1, 1m)], "CASH", "Defective");
        await Should.ThrowAsync<ValidationException>(() => returns.ReturnAsync(command));
        await returns.ReturnAsync(command with { Lines = [new ReturnLineInput(1, 1m, Serials: ["GPU-002"])] });
        Unit("GPU-001").State.ShouldBe(SerialState.Sold);
        Unit("GPU-002").State.ShouldBe(SerialState.InStock);
    }

    [Fact]
    public async Task The_salesperson_is_kept_with_the_item()
    {
        await SetUpAsync();
        var carl = Store.Users.Single(u => u.Username == "carl").Id;
        var settings = _app.Get<GadgetSettingsHandler>();
        var s = await settings.GetAsync();
        await settings.SaveAsync(new SaveGadgetSettingsCommand(s.Lenders, s.Slots, s.QuotationDays, s.ReservationDays, s.DepositRule, true));
        await Should.ThrowAsync<ValidationException>(() => SellGpuAsync());
        await SellAsync(new CartInput(PriceMode.Auto, [Gpu("GPU-001")], SalespersonId: carl), new TenderInput("CASH", 20000m));
        Store.Sales.Single().Lines.Single().SalespersonName.ShouldBe("Carl Cashier");
    }

    [Fact]
    public async Task Units_scanned_later_close_the_gap_with_the_stock()
    {
        await SetUpAsync();
        await DeliverAsync(new StockLineInput(_gpu, Pc, 2m, 15000m, Serials: ["GPU-003"]));
        var serials = _app.Get<SerialHandler>();
        var gap = (await serials.GapsAsync()).Single();
        (gap.OnHand, gap.WithSerial).ShouldBe((4m, 3));
        await serials.RegisterAsync(new RegisterSerialsCommand(_gpu, ["GPU-004"]));
        (await serials.GapsAsync()).ShouldBeEmpty();
        OnHand(_gpu).ShouldBe(4m);
    }
}

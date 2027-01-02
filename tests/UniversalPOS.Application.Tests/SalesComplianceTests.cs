using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Customers;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Tests;

/// <summary>Sprint 06: series numbers, grand total, e-journal, special discounts, buyer details, returns, registered layout.</summary>
public sealed partial class SalesTests
{
    private ReturnHandler Returns => _app.Get<ReturnHandler>();

    private async Task<Guid> MedicineAsync()
    {
        var id = await Products.CreateAsync(new CreateProductCommand("MED", "Paracetamol 500", null, ProductType.Stock, Unit("PC"),
            Tax(DefaultTaxCategories.Vat), null, null, false, null, 112m));
        await Products.SetComplianceFlagsAsync(new SetProductComplianceFlagsCommand(id, true, false, true));
        await Deliver(id, Unit("PC"), 10, 50m);
        return id;
    }

    private static SpecialDiscountInput Senior(string id = "OSCA-12345") => new("SC", "Lola Remedios", id);

    private static string Text(ReceiptDocument receipt) => string.Join('\n', ReceiptBuilder.ToText(receipt));

    [Fact]
    public async Task Sales_and_voids_get_gap_free_series_numbers_the_grand_total_and_e_journal_entries()
    {
        await SetUpAsync();
        var coke = await CokeAsync();

        var first = await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 1)), [Cash(112)]));
        var second = await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 2)), [Cash(224)]));
        var voidNumber = await Checkout.VoidAsync(new VoidSaleCommand(first.SaleId, "Wrong item"));

        first.SeriesNumber.ShouldBe("0000000001");
        second.SeriesNumber.ShouldBe("0000000002");
        voidNumber.ShouldBe("0000000001");
        var totals = await _app.Get<EJournalHandler>().TotalsAsync();
        totals.GrandTotal.ShouldBe(336m);
        totals.Voids.ShouldBe(112m);
        totals.SalesCount.ShouldBe(2);
        totals.VoidCount.ShouldBe(1);
        totals.TotalsMatch.ShouldBeTrue();
        totals.LastSeriesNumber.ShouldBe("0000000002");
        Store.Journal.Select(j => j.DocumentType).ShouldBe([DocumentTypes.Sale, DocumentTypes.Sale, DocumentTypes.Void]);
        Store.Journal[0].Text.ShouldContain("Ref No.");
        Store.Journal[0].Text.ShouldContain("NOT AN INVOICE");
        Store.Journal[2].Text.ShouldContain("VOIDED AMOUNT");
    }

    [Fact]
    public async Task A_failed_sale_takes_no_number_and_adds_nothing_to_the_totals()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        Store.FailOnEnqueue = e => e == SalesEvents.SaleCompleted ? new InvalidOperationException("disk full") : null;

        await Should.ThrowAsync<InvalidOperationException>(() =>
            Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 1)), [Cash(112)])));

        Store.TotalEntries.ShouldBeEmpty();
        Store.Journal.ShouldBeEmpty();
        Store.Sales.ShouldBeEmpty();
    }

    [Fact]
    public async Task Senior_citizen_discount_removes_vat_takes_20_percent_and_keeps_the_id_encrypted()
    {
        await SetUpAsync();
        var med = await MedicineAsync();
        await SignIn.SignInWithPinAsync("carl", CashierPin);
        var cart = Cart(new CartLineInput(med, Unit("PC"), 1)) with { Special = Senior() };

        var priced = await Till.PriceAsync(cart);
        var result = await Checkout.CompleteAsync(new CompleteSaleCommand(cart, [Cash(80)]));

        priced.Total.ShouldBe(80m);
        priced.VatExemptions.ShouldBe(12m);
        priced.SpecialDiscounts.ShouldBe(20m);
        priced.Lines[0].HasSpecial.ShouldBeTrue();
        result.Total.ShouldBe(80m);
        var sale = Store.Sales.Single();
        sale.SpecialDiscountType.ShouldBe("SC");
        sale.VatAmount.Amount.ShouldBe(0m);
        var b = Store.Beneficiaries.Single();
        b.IdNumberProtected.ShouldStartWith("enc:");
        b.IdNumberProtected.ShouldNotContain("OSCA");
        b.IdLast4.ShouldBe("2345");
        var receipt = Text(await Checkout.GetReceiptAsync(sale.Id, PaperWidth.Mm80));
        receipt.ShouldContain("••••2345");
        receipt.ShouldNotContain("OSCA-12345");
        receipt.ShouldContain("Less VAT (SC/PWD)");
        receipt.ShouldContain("Signature");

        var register = await _app.Get<DiscountRegisterHandler>().ListAsync(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31),
            approvalId: (await _app.Get<ApprovalService>().ApproveAsync(Permissions.EJournalView, "mara", ManagerPin)).Id);
        register.Single().Discount.ShouldBe(20m);
        register.Single().VatExemption.ShouldBe(12m);
        register.Single().MaskedId.ShouldBe("••••2345");
    }

    [Fact]
    public async Task Bnpc_discount_stops_at_the_weekly_cap_and_starts_again_next_week()
    {
        await SetUpAsync();
        var rice = await RiceAsync();
        await Products.SetComplianceFlagsAsync(new SetProductComplianceFlagsCommand(rice, false, true, true));
        var cart = Cart(new CartLineInput(rice, Unit("SACK"), 1)) with { Special = Senior() };

        var first = await Checkout.CompleteAsync(new CompleteSaleCommand(cart, [Cash(1140)]));
        var second = await Till.PriceAsync(Cart(new CartLineInput(rice, Unit("SACK"), 2)) with { Special = Senior("osca 12345") });
        first.Total.ShouldBe(1140m); // ₱1,200 less 5 %
        second.SpecialDiscounts.ShouldBe(65m); // ₱1,300 of the ₱2,500 cap left
        second.SpecialNote!.ShouldContain("1,300.00");

        _app.Clock.Advance(TimeSpan.FromDays(2)); // Saturday → Monday: a new week
        var nextWeek = await Till.PriceAsync(Cart(new CartLineInput(rice, Unit("SACK"), 2)) with { Special = Senior() });
        nextWeek.SpecialDiscounts.ShouldBe(120m);
    }

    [Fact]
    public async Task Special_discounts_must_be_switched_on_and_need_a_qualifying_item()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        var med = await MedicineAsync();

        (await Should.ThrowAsync<ValidationException>(() => Till.PriceAsync(
                Cart(new CartLineInput(med, Unit("PC"), 1)) with { Special = new SpecialDiscountInput("SOLO", "Ana", "SP-1234") })))
            .Message.ShouldContain("not switched on");
        await Should.ThrowAsync<ValidationException>(() => Checkout.CompleteAsync(new CompleteSaleCommand(
            Cart(new CartLineInput(coke, Unit("PC"), 1)) with { Special = Senior() }, [Cash(112)])));
        await Should.ThrowAsync<ValidationException>(() => Till.PriceAsync(
            Cart(new CartLineInput(med, Unit("PC"), 1)) with { Special = new SpecialDiscountInput("SC", "Lola", "1") }));
    }

    [Fact]
    public async Task Buyer_details_are_asked_from_1000_and_print_with_the_tin()
    {
        await SetUpAsync();
        var rice = await RiceAsync();
        var cart = Cart(new CartLineInput(rice, Unit("SACK"), 1));

        (await Till.PriceAsync(cart)).AskBuyerDetails.ShouldBeTrue();
        (await Till.PriceAsync(Cart(new CartLineInput(rice, Unit("KG"), 1)))).AskBuyerDetails.ShouldBeFalse();
        var sale = await Checkout.CompleteAsync(new CompleteSaleCommand(cart, [Cash(1200)], Buyer: new BuyerInput("ABC Feeds Inc.", "Lipa City",
            "123456789000")));

        Store.Sales.Single().BuyerTinProtected.ShouldStartWith("enc:");
        var receipt = Text(await Checkout.GetReceiptAsync(sale.SaleId, PaperWidth.Mm80));
        receipt.ShouldContain("ABC Feeds Inc.");
        receipt.ShouldContain("123-456-789-000");
        await Should.ThrowAsync<ValidationException>(() => Checkout.CompleteAsync(new CompleteSaleCommand(cart, [Cash(1200)],
            Buyer: new BuyerInput(null, null, "123"))));
    }

    [Fact]
    public async Task Registered_layout_prints_only_with_complete_bir_details_and_old_sales_stay_unregistered()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        var before = await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 1)), [Cash(112)]));
        _app.Clock.Advance(TimeSpan.FromMinutes(1));
        var details = new TerminalRegistrationDetails("Bigasan ni Juan", "Lipa City", true, "123456789-00000", null, "Juan Dela Cruz",
            "Lipa City", "123-456-789-00000", "ACC-2027-001", new DateOnly(2027, 1, 1), new DateOnly(2032, 1, 1), "PTU-0001", new DateOnly(2027, 1, 5),
            "MIN-123", "SN-Z108-1", null);

        var view = await _app.Get<BirRegistrationHandler>().SaveAsync(new SaveBirRegistrationCommand(details with { Min = "" }));
        view.IsComplete.ShouldBeFalse();
        view.Missing.ShouldBe(["MIN"]);
        _app.Clock.Advance(TimeSpan.FromMinutes(1));
        (await _app.Get<BirRegistrationHandler>().SaveAsync(new SaveBirRegistrationCommand(details))).IsComplete.ShouldBeTrue();
        _app.Clock.Advance(TimeSpan.FromMinutes(1));
        var after = await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 1)), [Cash(112)]));

        var registered = Text(await Checkout.GetReceiptAsync(after.SaleId, PaperWidth.Mm80));
        registered.ShouldContain("CASH INVOICE");
        registered.ShouldContain("Invoice No.");
        registered.ShouldContain("VAT REG TIN 123-456-789-00000");
        registered.ShouldContain("PTU No. PTU-0001");
        registered.ShouldNotContain("NOT AN INVOICE");
        var old = Text(await Checkout.GetReceiptAsync(before.SaleId, PaperWidth.Mm80));
        old.ShouldContain("NOT AN INVOICE");
        old.ShouldNotContain("CASH INVOICE");
        old.ShouldNotContain("Invoice No.");

        _app.Clock.Advance(TimeSpan.FromMinutes(1));
        // Registered documents were printed: incomplete details and a plain clear are refused.
        (await Should.ThrowAsync<ValidationException>(() => _app.Get<BirRegistrationHandler>().SaveAsync(
            new SaveBirRegistrationCommand(details with { Min = "" })))).Message.ShouldContain("MIN");
        (await Should.ThrowAsync<ValidationException>(() => _app.Get<BirRegistrationHandler>().ClearAsync())).Message.ShouldContain("cancellation");
        await _app.Get<BirRegistrationHandler>().ClearAsync(cancellationReference: "RDO 59 letter 2027-01");
        _app.Clock.Advance(TimeSpan.FromMinutes(1));
        var cart = new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 1)), [Cash(112)]);
        (await Should.ThrowAsync<ValidationException>(() => Checkout.CompleteAsync(cart))).Message.ShouldContain("cancelled");
        await _app.Get<BirRegistrationHandler>().SaveAsync(new SaveBirRegistrationCommand(details with { Min = "" }));
        _app.Clock.Advance(TimeSpan.FromMinutes(1));
        (await Should.ThrowAsync<ValidationException>(() => Checkout.CompleteAsync(cart))).Message.ShouldContain("cancelled");
        (await _app.Get<BirRegistrationHandler>().GetAsync()).Stopped.ShouldBeTrue();
        await _app.Get<BirRegistrationHandler>().SaveAsync(new SaveBirRegistrationCommand(details with { Min = "MIN-456" }));
        _app.Clock.Advance(TimeSpan.FromMinutes(1));
        var again = await Checkout.CompleteAsync(cart);
        Text(await Checkout.GetReceiptAsync(again.SaleId, PaperWidth.Mm80)).ShouldContain("MIN-456");
        again.SeriesNumber.ShouldBe("0000000003");
    }

    [Fact]
    public async Task A_partial_return_needs_a_manager_puts_stock_back_and_blocks_a_later_void()
    {
        await SetUpAsync();
        var rice = await RiceAsync();
        var sale = await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(rice, Unit("SACK"), 3)), [Cash(3600)]));
        await SignIn.SignInWithPinAsync("carl", CashierPin);
        var command = new ReturnSaleCommand(sale.SaleId, [new ReturnLineInput(1, 1)], "CASH", "Wet sack");

        await Should.ThrowAsync<ApprovalRequiredException>(() => Returns.ReturnAsync(command));
        var grant = await _app.Get<ApprovalService>().ApproveAsync(Permissions.SalesReturn, "mara", ManagerPin);
        var result = await Returns.ReturnAsync(command with { ApprovalId = grant.Id });

        result.Number.ShouldBe("0000000001");
        result.Refund.ShouldBe(1200m);
        result.CashOut.ShouldBeTrue();
        OnHand(rice).ShouldBe(450m); // 500 − 75 sold + 25 back
        Store.Movements.ShouldContain(m => m.Type == StockMovementType.Return && m.QuantityDelta.Value == 25m);
        Store.Sales.Single().Status.ShouldBe(SaleStatus.Completed);
        var preview = await Returns.PreviewAsync(sale.SaleId);
        preview.Lines.Single().Left.ShouldBe(2m);
        preview.Returns.Single().Total.ShouldBe(1200m);
        (await _app.Get<EJournalHandler>().TotalsAsync((await _app.Get<ApprovalService>().ApproveAsync(Permissions.EJournalView, "mara",
            ManagerPin)).Id)).Returns.ShouldBe(1200m);
        Store.Journal.Last().DocumentType.ShouldBe(DocumentTypes.Return);
        Store.Journal.Last().Text.ShouldContain("REFUND");

        await SignIn.SignInWithPinAsync("owner", OwnerPin);
        (await Should.ThrowAsync<ValidationException>(() => Checkout.VoidAsync(new VoidSaleCommand(sale.SaleId, "Mistake"))))
            .Message.ShouldContain("returns");
        await Should.ThrowAsync<ValidationException>(() => Returns.ReturnAsync(command with { Lines = [new ReturnLineInput(1, 3)] }));
        var damaged = await Returns.ReturnAsync(command with { Lines = [new ReturnLineInput(1, 2, Restock: false)] });
        damaged.Refund.ShouldBe(2400m);
        OnHand(rice).ShouldBe(450m);
        (await Returns.PreviewAsync(sale.SaleId)).Blocked.ShouldNotBeNull();
    }

    [Fact]
    public async Task Returns_are_refused_after_the_window()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        var sale = await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(coke, Unit("PC"), 1)), [Cash(112)]));
        _app.Clock.Advance(TimeSpan.FromDays(31));

        (await Returns.PreviewAsync(sale.SaleId)).Blocked!.ShouldContain("30 days");
        await Should.ThrowAsync<ValidationException>(() => Returns.ReturnAsync(new ReturnSaleCommand(sale.SaleId, [new ReturnLineInput(1, 1)],
            "CASH", "Late")));
    }

    [Fact]
    public async Task A_credit_sale_return_goes_back_to_the_customers_account()
    {
        await SetUpAsync();
        var rice = await RiceAsync();
        var juan = await _app.Get<CustomerHandler>().AddAsync(new AddCustomerCommand(null, "Juan Dela Cruz", null, null, null, 5000));
        var sale = await Checkout.CompleteAsync(new CompleteSaleCommand(
            new CartInput(PriceMode.Auto, [new CartLineInput(rice, Unit("KG"), 20)], CustomerId: juan),
            [new TenderInput(PaymentMethodSetting.AccountCode, 1000)]));

        var preview = await Returns.PreviewAsync(sale.SaleId);
        preview.Methods[0].Code.ShouldBe(PaymentMethodSetting.AccountCode);
        var result = await Returns.ReturnAsync(new ReturnSaleCommand(sale.SaleId, [new ReturnLineInput(1, 5)], PaymentMethodSetting.AccountCode,
            "Too much"));

        result.Refund.ShouldBe(250m);
        result.CustomerBalance.ShouldBe(750m);
        var reversal = Store.CustomerTransactions.Last();
        reversal.Type.ShouldBe(CustomerTransactionType.ChargeReversal);
        reversal.Amount.Amount.ShouldBe(-250m);
    }

    [Fact]
    public async Task E_journal_exports_as_text_and_csv_and_held_carts_drop_the_beneficiary()
    {
        await SetUpAsync();
        var med = await MedicineAsync();
        await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(med, Unit("PC"), 1)), [Cash(112)]));
        var journal = _app.Get<EJournalHandler>();

        var txt = await journal.ExportAsync(new DateOnly(2026, 12, 12), new DateOnly(2026, 12, 12), ExportFormat.Text);
        var csv = await journal.ExportAsync(new DateOnly(2026, 12, 12), new DateOnly(2026, 12, 12), ExportFormat.Csv);

        txt.Count.ShouldBe(1);
        txt.Content.ShouldContain("Paracetamol 500");
        csv.FileName.ShouldEndWith(".csv");
        csv.Content.ShouldStartWith("sequence,date_time,document_type");
        Store.Audit.ShouldContain(a => a.Action == "ejournal.exported");

        await Checkout.HoldAsync(new HoldCartCommand(Cart(new CartLineInput(med, Unit("PC"), 1)) with { Special = Senior() }));
        Store.HeldCarts.Single().CartJson.ShouldNotContain("OSCA");
    }
}

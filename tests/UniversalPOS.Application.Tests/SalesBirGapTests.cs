using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Reports;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Compliance;

namespace UniversalPOS.Application.Tests;

/// <summary>Sprint 49: the ten gaps of the BIR readiness check.</summary>
public sealed partial class SalesTests
{
    private static readonly TerminalRegistrationDetails BirDetails = new("Bigasan ni Juan", "Lipa City", true, "123-456-789-00000", null,
        "Juan Dela Cruz", "Lipa City", "987-654-321-00000", "ACC-1", new DateOnly(2026, 1, 1), new DateOnly(2031, 1, 1), "PTU-1",
        new DateOnly(2026, 1, 5), "MIN-123", "SN-1", null);

    private BirReportsHandler Bir => _app.Get<BirReportsHandler>();

    private HandwrittenDocumentHandler Manuals => _app.Get<HandwrittenDocumentHandler>();

    private DateOnly Today => DateOnly.FromDateTime(_app.Clock.UtcNow.AddHours(8).DateTime); // Manila

    private async Task RegisterAsync(TerminalRegistrationDetails? details = null)
    {
        await _app.Get<BirRegistrationHandler>().SaveAsync(new SaveBirRegistrationCommand(details ?? BirDetails));
        _app.Clock.Advance(TimeSpan.FromMinutes(1));
    }

    private Task<CompleteSaleResult> SellAsync(Guid product, decimal quantity = 1, SpecialDiscountInput? special = null, decimal tender = 1000) =>
        Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(product, Unit("PC"), quantity)) with { Special = special }, [Cash(tender)]));

    private async Task<string> ReceiptAsync(CompleteSaleResult sale) => Text(await Checkout.GetReceiptAsync(sale.SaleId, PaperWidth.Mm80));

    /// <summary>A whole printed line, upper and lower case as written.</summary>
    private static bool Has(string text, string line) => text.Split('\n').Any(l => l.Trim() == line);

    private async Task CloseShiftAsync()
    {
        var expected = (await Shifts.GetStatusAsync()).Open!.Expected;
        await Shifts.CloseAsync(new CloseShiftCommand(new CountInput(null, expected), null), PaperWidth.Mm80);
    }

    private async Task<Guid> ExemptAsync()
    {
        var id = await Products.CreateAsync(new CreateProductCommand("VEG", "Ampalaya", null, ProductType.Stock, Unit("PC"),
            Tax(DefaultTaxCategories.VatExempt), null, null, false, null, 50m));
        await Deliver(id, Unit("PC"), 10, 20m);
        return id;
    }

    [Fact]
    public async Task Registered_receipts_show_withholding_tax_and_mark_exempt_sales()
    {
        await SetUpAsync();
        var (coke, veg, med) = (await CokeAsync(), await ExemptAsync(), await MedicineAsync());
        (await ReceiptAsync(await SellAsync(coke))).ShouldNotContain("Withholding");
        await RegisterAsync();

        var plain = await ReceiptAsync(await SellAsync(coke));
        plain.ShouldContain("Less: Withholding Tax");
        Has(plain, "VAT-EXEMPT SALE").ShouldBeFalse();
        plain.ShouldNotContain(ReceiptBuilder.NoInputTaxNote);
        Has(await ReceiptAsync(await SellAsync(veg)), "VAT-EXEMPT SALE").ShouldBeTrue();
        Has(await ReceiptAsync(await SellAsync(med, special: Senior())), "VAT-EXEMPT SALE").ShouldBeTrue();
        var mixed = await ReceiptAsync(await Checkout.CompleteAsync(new CompleteSaleCommand(
            Cart(new CartLineInput(coke, Unit("PC"), 1), new CartLineInput(veg, Unit("PC"), 1)), [Cash(500)])));
        Has(mixed, "VAT-EXEMPT SALE").ShouldBeFalse();
        mixed.ShouldContain("1 PC x 50.00 E");
        mixed.ShouldContain("E = VAT-exempt item");
    }

    [Fact]
    public async Task A_non_vat_counter_prints_percentage_tax_or_exempt_and_no_vat()
    {
        await SetUpAsync();
        var (coke, veg, med) = (await CokeAsync(), await ExemptAsync(), await MedicineAsync());
        await RegisterAsync(BirDetails with { VatRegistered = false });

        var sale = await SellAsync(coke);
        var text = await ReceiptAsync(sale);
        text.ShouldContain("NON-VAT REG TIN");
        text.ShouldContain("Sales subject to percentage tax           112.00");
        text.ShouldContain("Exempt sales");
        text.ShouldContain("THIS DOCUMENT IS NOT VALID FOR CLAIM OF INPUT");
        text.ShouldNotContain("VATable");
        Store.Sales.Single().VatAmount.Amount.ShouldBe(0m);
        (await ReceiptAsync(await SellAsync(veg))).Split('\n').ShouldContain(l => l.Trim() == "EXEMPT");

        // Senior discount: 20% of the full price, no VAT to take off.
        var senior = await SellAsync(med, special: Senior());
        senior.Total.ShouldBe(89.6m);
        Store.Sales.Last().VatExemptions.Amount.ShouldBe(0m);

        await RegisterAsync(BirDetails with { VatRegistered = false, PercentageTax = false });
        var exempt = await ReceiptAsync(await SellAsync(coke));
        exempt.Split('\n').ShouldContain(l => l.Trim() == "EXEMPT");
        exempt.ShouldContain("Sales subject to percentage tax             0.00");
    }

    [Fact]
    public async Task Slips_say_they_are_not_valid_for_input_tax_and_a_registered_counter_never_says_not_registered()
    {
        await SetUpCashAsync();
        var coke = await CokeAsync();
        var customer = await _app.Get<CustomerHandler>().AddAsync(new AddCustomerCommand(null, "Juan", null, null, null, 5000));
        await RegisterAsync();
        await Shifts.OpenAsync(new OpenShiftCommand(1000));
        var first = await SellAsync(coke);
        var second = await SellAsync(coke);
        await Checkout.VoidAsync(new VoidSaleCommand(first.SaleId, "Wrong item"));
        await Returns.ReturnAsync(new ReturnSaleCommand(second.SaleId, [new ReturnLineInput(1, 1)], "CASH", "Dented"));
        await Shifts.CashMoveAsync(new CashMoveCommand(true, CashReason.ChangeFund, 50, null), PaperWidth.Mm80);
        await _app.Get<CustomerPaymentHandler>().TakePaymentAsync(new TakePaymentCommand(customer, 300, "CASH", 300));

        foreach (var type in new[] { DocumentTypes.Void, DocumentTypes.Return, DocumentTypes.CashIn, DocumentTypes.Payment })
        {
            var text = Store.Journal.Single(j => j.DocumentType == type).Text;
            text.ShouldContain("NOT VALID FOR CLAIM OF INPUT", customMessage: type);
            text.ShouldNotContain("NOT YET REGISTERED", customMessage: type);
        }

        var day = Today;
        var statement = Text(CustomerDocuments.Statement(
            await _app.Get<CustomerHandler>().StatementAsync(new StatementQuery(customer, day, day, StatementFilter.All)), PaperWidth.Mm80));
        statement.ShouldContain("NOT VALID FOR CLAIM OF INPUT");
        statement.ShouldNotContain("NOT YET REGISTERED");
    }

    [Fact]
    public async Task After_the_z_nothing_more_is_sold_voided_or_opened_for_that_day()
    {
        await SetUpCashAsync();
        var coke = await CokeAsync();
        await Shifts.OpenAsync(new OpenShiftCommand(1000));
        var sale = await SellAsync(coke);
        await CloseShiftAsync();
        (await Readings.CheckZAsync()).ClosesToday.ShouldBeTrue();
        await Readings.TakeZAsync(PaperWidth.Mm80);

        (await Should.ThrowAsync<ValidationException>(() => Shifts.OpenAsync(new OpenShiftCommand(1000)))).Message.ShouldContain("closed");
        (await Should.ThrowAsync<ValidationException>(() => SellAsync(coke))).Message.ShouldContain("closed");
        (await Should.ThrowAsync<ValidationException>(() => Checkout.VoidAsync(new VoidSaleCommand(sale.SaleId, "Late"))))
            .Message.ShouldContain("already in a Z-reading");

        // Setting the clock back doesn't open the day again.
        _app.Clock.Advance(TimeSpan.FromDays(-2));
        (await Should.ThrowAsync<ValidationException>(() => Shifts.OpenAsync(new OpenShiftCommand(1000)))).Message.ShouldContain("correct the date");
        _app.Clock.Advance(TimeSpan.FromDays(3));
        await Shifts.OpenAsync(new OpenShiftCommand(1000));
        await SellAsync(coke);
    }

    [Fact]
    public async Task A_shift_past_midnight_stays_one_business_day_and_each_missed_day_gets_its_own_z()
    {
        await SetUpCashAsync();
        var coke = await CokeAsync();
        var day1 = Today;
        _app.Clock.Advance(TimeSpan.FromHours(13)); // 10 PM in Manila
        await Shifts.OpenAsync(new OpenShiftCommand(1000));
        await SellAsync(coke);
        _app.Clock.Advance(TimeSpan.FromHours(3)); // 1 AM
        await SellAsync(coke);
        await CloseShiftAsync();
        _app.Clock.Advance(TimeSpan.FromHours(7)); // 8 AM, the Z of day 1 was forgotten
        await Shifts.OpenAsync(new OpenShiftCommand(1000));
        await SellAsync(coke, 3);
        (await Shifts.GetStatusAsync()).MissedZ!.ShouldContain("that day only");

        // The missed day can be closed while today's shift is open.
        var check = await Readings.CheckZAsync();
        check.Day.ShouldBe(day1);
        check.ClosesToday.ShouldBeFalse();
        var z1 = await Readings.TakeZAsync(PaperWidth.Mm80);
        z1.NetSales.ShouldBe(224m);
        await SellAsync(coke);
        (await Readings.CheckZAsync()).Blocked!.ShouldContain("still open");
        await CloseShiftAsync();
        var z2 = await Readings.TakeZAsync(PaperWidth.Mm80);

        z2.NetSales.ShouldBe(448m);
        z2.PresentGrandTotal.ShouldBe(672m);
        var (a, b) = (Store.Readings.Single(r => r.ZCounter == 1), Store.Readings.Single(r => r.ZCounter == 2));
        (a.BusinessDate, b.BusinessDate).ShouldBe((day1, day1.AddDays(1)));
        (a.FromSequence, a.ToSequence, b.FromSequence, b.ToSequence).ShouldBe((1, 2, 3, 4));
        b.PreviousGrandTotal.ShouldBe(a.PresentGrandTotal);
        b.PeriodFrom.ShouldBe(a.PeriodTo);
    }

    [Fact]
    public async Task A_registered_counter_closes_its_shift_within_a_day()
    {
        await SetUpCashAsync();
        var coke = await CokeAsync();
        await Shifts.OpenAsync(new OpenShiftCommand(1000));
        _app.Clock.Advance(TimeSpan.FromHours(25));
        await SellAsync(coke); // not registered: as before
        await RegisterAsync();
        (await Should.ThrowAsync<ValidationException>(() => SellAsync(coke))).Message.ShouldContain("24 hours");
    }

    [Fact]
    public async Task Readings_show_discounts_per_type_vat_adjustments_and_net_after_voids_and_returns()
    {
        await SetUpCashAsync();
        var (coke, med) = (await CokeAsync(), await MedicineAsync());
        await Shifts.OpenAsync(new OpenShiftCommand(1000));
        await SellAsync(med, special: Senior()); // 112: VAT 12 off, 20 off, 80 paid
        var wrong = await SellAsync(coke);
        var dented = await SellAsync(coke, 2);
        await Checkout.VoidAsync(new VoidSaleCommand(wrong.SaleId, "Wrong item"));
        await Returns.ReturnAsync(new ReturnSaleCommand(dented.SaleId, [new ReturnLineInput(1, 1)], "CASH", "Dented"));
        await CloseShiftAsync();
        await Readings.TakeZAsync(PaperWidth.Mm80);

        foreach (var text in Store.Readings.Select(r => r.Text))
        {
            var lines = text.Split('\n').Select(l => string.Join(' ', l.Split(' ', StringSplitOptions.RemoveEmptyEntries))).ToList();
            lines.ShouldContain("Gross sales 448.00");
            lines.ShouldContain("Senior citizen (1) 20.00");
            lines.ShouldContain("Person with disability (0) 0.00");
            lines.ShouldContain("Less voids (1) 112.00");
            lines.ShouldContain("Less returns (1) 112.00");
            lines.ShouldContain("Senior citizen VAT 12.00");
            lines.ShouldContain("VAT on voids 12.00");
            lines.ShouldContain("VAT on returns 12.00");
            lines.ShouldContain("NET SALES 192.00");
            lines.ShouldContain("VATable sales 100.00");
            lines.ShouldContain("VAT amount 12.00");
            lines.ShouldContain("VAT-exempt sales 80.00");
        }
    }

    [Fact]
    public void A_reading_from_before_keeps_its_old_layout()
    {
        var old = new ReadingTotals(ReadingType.Z, "Z-1", 1, null, new DateOnly(2026, 12, 1), DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 100, 0, 0, 0,
            100, 89.29m, 10.71m, 0, 0, 10, 0, 1, 1, 0, "1", "1", "1", "1", null, null, 0, 100, [], 0, 0, 0, [], 0, null, null, null, null, [], [], "Owner", null);
        var text = Text(ReceiptBuilder.BuildReading(new DocumentHeader("Store", "Main", null, null), old, PaperWidth.Mm80));
        text.ShouldContain("Less SC/PWD/special disc.");
        text.ShouldContain("NET SALES                                 100.00");
        text.ShouldNotContain("VAT ADJUSTMENTS");
    }

    [Fact]
    public async Task The_bir_summary_has_the_annex_columns_and_deducts_handwritten_replacements()
    {
        await SetUpCashAsync();
        var (coke, med) = (await CokeAsync(), await MedicineAsync());
        await RegisterAsync();
        await Shifts.OpenAsync(new OpenShiftCommand(1000));
        await SellAsync(med, special: Senior());
        var sale = await SellAsync(coke, 2);
        var record = new RecordHandwrittenCommand(sale.SaleId, "B-0042", Today, "Buyer needs it for input tax");
        (await Manuals.RecordAsync(record)).Amount.ShouldBe(224m);
        (await Should.ThrowAsync<ValidationException>(() => Manuals.RecordAsync(record))).Message.ShouldContain("already replaced");
        (await Should.ThrowAsync<ValidationException>(() => Checkout.VoidAsync(new VoidSaleCommand(sale.SaleId, "x")))).Message.ShouldContain("B-0042");
        // A later return on the replaced sale is not deducted a second time.
        await Returns.ReturnAsync(new ReturnSaleCommand(sale.SaleId, [new ReturnLineInput(1, 1)], "CASH", "Dented"));
        await CloseShiftAsync();
        await Readings.TakeZAsync(PaperWidth.Mm80);

        var table = await Bir.RunAsync(BirReportKind.SalesSummary, Today, Today);
        string Cell(string column) => table.Rows.Single()[table.Columns.ToList().IndexOf(column)];
        table.Rows.Single().Count.ShouldBe(table.Columns.Count);
        table.Totals!.Count.ShouldBe(table.Columns.Count);
        Cell("Beginning SI No.").ShouldBe("0000000001");
        Cell("Ending SI No.").ShouldBe("0000000002");
        Cell("Gross sales for the day").ShouldBe("336.00");
        Cell("Discount SC").ShouldBe("20.00");
        Cell("VAT adj. SC").ShouldBe("12.00");
        Cell("Returns").ShouldBe("112.00");
        Cell("Sales issued with manual SI (RR 16-2018)").ShouldBe("112.00"); // 224 replaced, 112 of it given back
        Cell("VAT payable").ShouldBe("0.00"); // 24 − 12 returned − 12 on the booklet
        Cell("Net sales").ShouldBe("80.00");
        Cell("Z-counter").ShouldBe("1");
        table.Header!.ShouldContain("VAT REG TIN 123-456-789-00000");
        table.Header!.ShouldContain("MIN MIN-123");
        table.Header!.ShouldContain(h => h.StartsWith("Generated "));
        var csv = (await Bir.ExportAsync(BirReportKind.SalesSummary, Today, Today)).Content;
        csv.ShouldContain("TindahanMate POS");
        var printed = Reports.ReportsHandler.ToReceipt(table, PaperWidth.Mm58).Lines.OfType<ReceiptColumnsLine>().ToList();
        printed.ShouldContain(l => l.Left.Contains("VAT adj. SC") && l.Right == "12.00"); // every column prints, not only the first and last
        (await Bir.RunAsync(BirReportKind.ManualInvoices, Today, Today)).Rows.Single().ShouldContain("B-0042");
    }

    [Fact]
    public async Task Discount_books_show_the_full_id_and_the_solo_parents_child()
    {
        await SetUpAsync();
        var med = await MedicineAsync();
        var settings = await _app.Get<ComplianceSettingsHandler>().GetAsync();
        await _app.Get<ComplianceSettingsHandler>().SaveAsync(new SaveComplianceSettingsCommand(settings with
        {
            Rules = settings.Rules.Select(r => r.Code == "SOLO" ? r with { Enabled = true } : r).ToList(),
        }));
        await SellAsync(med, special: Senior() with { Tin = "111-222-333" });
        await SellAsync(med, special: new SpecialDiscountInput("SOLO", "Ana Cruz", "SPIC-777", ChildName: "Ben Cruz", ChildBirthDate: new DateOnly(2020, 12, 13)));

        var senior = (await Bir.RunAsync(BirReportKind.SeniorBook, Today, Today)).Rows.Single();
        senior.ShouldContain("OSCA-12345");
        senior.ShouldContain("111-222-333");
        senior.TakeLast(6).ShouldBe(["112.00", "12.00", "100.00", "0.00", "20.00", "80.00"]);
        (await Bir.RunAsync(BirReportKind.PwdBook, Today, Today)).Rows.ShouldBeEmpty();
        var solo = (await Bir.RunAsync(BirReportKind.SoloParentBook, Today, Today)).Rows.Single();
        solo.ShouldContain("Ben Cruz");
        solo.ShouldContain("2020-12-13");
        solo[5].ShouldBe("5"); // turns 6 tomorrow
        Store.Beneficiaries.Single(b => b.TypeCode == "SOLO").ChildNameProtected!.ShouldStartWith("enc:");
        Store.Audit.Select(a => a.Action).ShouldContain("bir_report.viewed");
    }

    [Fact]
    public async Task Bir_details_need_dates_and_branch_codes_before_they_switch_the_layout_on_and_test_details_clear_freely()
    {
        await SetUpAsync();
        var bir = _app.Get<BirRegistrationHandler>();
        async Task<string> Refused(TerminalRegistrationDetails d) =>
            (await Should.ThrowAsync<ValidationException>(() => bir.SaveAsync(new SaveBirRegistrationCommand(d)))).Message;
        (await Refused(BirDetails with { Tin = "123-456-789", AccreditationValidUntil = null })).ShouldSatisfyAllConditions(
            m => m.ShouldContain("TIN with the 5-digit branch code"), m => m.ShouldContain("valid until"));
        (await Refused(BirDetails with { AccreditationValidUntil = new DateOnly(2025, 1, 1) })).ShouldContain("before its date issued");
        (await Refused(BirDetails with { AccreditationValidFrom = new DateOnly(2021, 1, 1), AccreditationValidUntil = new DateOnly(2026, 1, 1) })).ShouldContain("expired");

        await RegisterAsync();
        await bir.ClearAsync();
        _app.Clock.Advance(TimeSpan.FromMinutes(1));
        (await bir.GetAsync()).Stopped.ShouldBeFalse();
        (await ReceiptAsync(await SellAsync(await CokeAsync()))).ShouldContain("NOT AN INVOICE");
    }

    [Fact]
    public async Task The_activity_log_shows_who_and_what_and_exports()
    {
        await SetUpAsync();
        var coke = await CokeAsync();
        await SellAsync(coke);
        var log = _app.Get<AuditLogViewer>();
        var row = (await log.RowsAsync(Today, Today)).First(r => r.Action == "sale.completed");
        row.UserName.ShouldNotBe("?");
        row.NewValues!.ShouldContain("112");
        var csv = await log.ExportAsync(Today, Today, ExportFormat.Csv);
        csv.Content.ShouldContain("values_before");
        csv.Content.ShouldContain(row.UserName);
        Text(await log.PrintAsync(Today, Today, PaperWidth.Mm58)).ShouldContain("sale.completed");
        Store.Audit.Select(a => a.Action).ShouldContain("audit.exported");
    }
}

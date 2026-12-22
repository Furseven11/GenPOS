using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Domain.Tests;

public sealed class ComplianceDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 1, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Branch = Guid.CreateVersion7();
    private static readonly Guid Device = Guid.CreateVersion7();
    private static readonly Guid User = Guid.CreateVersion7();

    private static Money M(decimal v) => new(v);

    private static SaleLineDraft Line(decimal qty, decimal price, TaxKind kind = TaxKind.Vat, decimal rate = 0.12m, bool qualified = false,
        bool bnpc = false, decimal discount = 0, bool returnable = true) =>
        new(Guid.CreateVersion7(), "SKU-1", "Item", Guid.CreateVersion7(), "PC", new Quantity(qty), new Quantity(qty), M(price), M(price),
            LinePriceSource.Retail, M(discount), Guid.CreateVersion7(), kind, rate, true, M(10), qualified, bnpc, returnable);

    private static SpecialDiscountRequest Sc(decimal capRemaining = 2500) =>
        SpecialDiscountRequest.From(ComplianceSettings.Default.Find("SC")!, M(2500 - capRemaining));

    private static Sale NewSale(IReadOnlyList<SaleLineDraft> lines, decimal cash, SaleExtras? extras = null, decimal saleDiscount = 0) =>
        new(Guid.CreateVersion7(), Tenant, Branch, Device, User, "SAL-1-000001", PriceMode.Auto, null, lines, M(saleDiscount),
            [new TenderDraft("CASH", "Cash", true, M(cash), null)], Now, null, null, extras);

    [Fact]
    public void Senior_citizen_on_a_vat_item_removes_vat_then_takes_20_percent()
    {
        // BIR worked example: ₱112 VAT-inclusive → ₱100 net of VAT → less 20 % (₱20) → ₱80 due, VAT-exempt.
        var (lines, totals) = SaleMath.Compute([Line(1, 112, qualified: true)], Money.Zero, Sc());

        lines[0].SpecialKind.ShouldBe(SpecialDiscountKind.Qualified);
        lines[0].VatExemption.ShouldBe(M(12));
        lines[0].SpecialDiscount.ShouldBe(M(20));
        lines[0].Net.ShouldBe(M(80));
        lines[0].Vat.ShouldBe(Money.Zero);
        totals.Total.ShouldBe(M(80));
        totals.VatExemptSales.ShouldBe(M(80));
        totals.VatableSales.ShouldBe(Money.Zero);
        totals.SpecialDiscounts.ShouldBe(M(20));
        totals.VatExemptions.ShouldBe(M(12));
    }

    [Fact]
    public void Special_discount_skips_items_not_flagged_and_keeps_their_vat()
    {
        var (lines, totals) = SaleMath.Compute([Line(1, 112, qualified: true), Line(1, 56)], Money.Zero, Sc());

        lines[1].SpecialKind.ShouldBeNull();
        lines[1].Vat.ShouldBe(M(6));
        totals.Total.ShouldBe(M(136));
        (totals.VatableSales + totals.Vat + totals.VatExemptSales + totals.ZeroRatedSales).ShouldBe(totals.Total);
    }

    [Fact]
    public void Bnpc_discount_is_5_percent_up_to_the_weekly_purchase_cap_without_vat_exemption()
    {
        // Rice is VAT-exempt; ₱1,500 already bought this week leaves ₱1,000 of the ₱2,500 cap → ₱50 off.
        var (lines, totals) = SaleMath.Compute([Line(1, 1300, TaxKind.VatExempt, 0, bnpc: true)], Money.Zero, Sc(capRemaining: 1000));

        lines[0].SpecialKind.ShouldBe(SpecialDiscountKind.Bnpc);
        lines[0].SpecialDiscount.ShouldBe(M(50));
        lines[0].VatExemption.ShouldBe(Money.Zero);
        totals.Total.ShouldBe(M(1250));
    }

    [Fact]
    public void Bnpc_cap_is_shared_over_lines_in_order_and_a_spent_cap_gives_nothing()
    {
        var (lines, _) = SaleMath.Compute(
            [Line(1, 2000, TaxKind.VatExempt, 0, bnpc: true), Line(1, 1000, TaxKind.VatExempt, 0, bnpc: true)], Money.Zero, Sc());

        lines[0].SpecialDiscount.ShouldBe(M(100));
        lines[1].SpecialDiscount.ShouldBe(M(25));

        var (spent, _) = SaleMath.Compute([Line(1, 500, TaxKind.VatExempt, 0, bnpc: true)], Money.Zero, Sc(capRemaining: 0));
        spent[0].SpecialKind.ShouldBeNull();
    }

    [Fact]
    public void Bnpc_on_a_vat_item_computes_vat_on_the_discounted_price()
    {
        var (lines, _) = SaleMath.Compute([Line(1, 112, bnpc: true)], Money.Zero, Sc());

        lines[0].SpecialDiscount.ShouldBe(M(5.60m));
        lines[0].Net.ShouldBe(M(106.40m));
        lines[0].Vat.ShouldBe(M(11.40m));
    }

    [Fact]
    public void No_double_discount_special_lines_refuse_a_line_discount_and_take_no_sale_discount_share()
    {
        Should.Throw<DomainException>(() => SaleMath.Compute([Line(1, 112, qualified: true, discount: 5)], Money.Zero, Sc()));

        var (lines, totals) = SaleMath.Compute([Line(1, 112, qualified: true), Line(1, 100)], M(10), Sc());
        lines[0].SaleDiscountShare.ShouldBe(Money.Zero);
        lines[1].SaleDiscountShare.ShouldBe(M(10));
        totals.Total.ShouldBe(M(170));

        Should.Throw<DomainException>(() => SaleMath.Compute([Line(1, 112, qualified: true)], M(1), Sc()));
    }

    [Fact]
    public void A_special_sale_needs_a_beneficiary_and_a_qualifying_item()
    {
        var extras = new SaleExtras("0000000001", Sc(), Guid.CreateVersion7(), "Juan Dela Cruz");
        var sale = NewSale([Line(1, 112, qualified: true)], 80, extras);
        sale.InvoiceNumber.ShouldBe("0000000001");
        sale.SpecialDiscountType.ShouldBe("SC");
        sale.Total.ShouldBe(M(80));

        Should.Throw<DomainException>(() => NewSale([Line(1, 112, qualified: true)], 80, extras with { BeneficiaryId = null }));
        Should.Throw<DomainException>(() => NewSale([Line(1, 112)], 112, extras));
    }

    [Fact]
    public void Series_numbers_are_zero_padded_and_only_go_up()
    {
        var series = new DocumentSeries(Guid.CreateVersion7(), Tenant, Device, SeriesType.Invoice);

        series.Next().ShouldBe("0000000001");
        series.Next().ShouldBe("0000000002");
        series.LastNumber.ShouldBe(2);
    }

    [Fact]
    public void Grand_total_adds_net_sales_and_never_goes_down()
    {
        var balance = new TerminalTotalBalance(Guid.CreateVersion7(), Tenant, Device, Now);
        var sale = NewSale([Line(2, 56)], 112);

        var entry = balance.Apply(Guid.CreateVersion7(), Branch, "SALE", sale.Id, "0000000001", TotalsDelta.ForSale(sale), Now);
        balance.Apply(Guid.CreateVersion7(), Branch, "VOID", sale.Id, "0000000001", TotalsDelta.ForVoid(sale), Now);

        entry.GrandTotalAfter.ShouldBe(M(112));
        balance.GrandTotal.ShouldBe(M(112));
        balance.Voids.ShouldBe(M(112));
        balance.Invoices.ShouldBe(1);
        balance.VoidCount.ShouldBe(1);
        Should.Throw<DomainException>(() => balance.Apply(Guid.CreateVersion7(), Branch, "SALE", sale.Id, "X",
            TotalsDelta.ForSale(sale) with { NetSales = M(-1) }, Now));
    }

    [Fact]
    public void A_replacement_terminal_carries_the_old_grand_total_once_and_keeps_adding()
    {
        var carried = new TerminalCarryOver(M(5000), M(5200), M(100), M(100), M(0), M(4464.29m), M(535.71m), M(0), M(0), M(56), M(0), 40, 1, 0);
        var balance = new TerminalTotalBalance(Guid.CreateVersion7(), Tenant, Device, Now);
        balance.CarryOver(carried, Now);
        balance.GrandTotal.ShouldBe(M(5000));
        balance.Invoices.ShouldBe(40);
        balance.EntryCount.ShouldBe(0);

        var sale = NewSale([Line(2, 56)], 112);
        var entry = balance.Apply(Guid.CreateVersion7(), Branch, "SALE", sale.Id, "0000000041", TotalsDelta.ForSale(sale), Now);
        entry.GrandTotalAfter.ShouldBe(M(5112));
        entry.Sequence.ShouldBe(1);

        // Never twice, and never on a terminal that has its own totals.
        Should.Throw<DomainException>(() => balance.CarryOver(carried, Now));
        Should.Throw<DomainException>(() => new TerminalTotalBalance(Guid.CreateVersion7(), Tenant, Device, Now)
            .CarryOver(carried with { GrandTotal = M(-1) }, Now));
    }

    [Fact]
    public void Partial_returns_refund_pro_rata_and_the_last_one_refunds_exactly_what_is_left()
    {
        var sale = NewSale([Line(3, 10)], 30);
        var first = Return(sale, 1, new Dictionary<int, ReturnedSoFar>());
        first.Total.ShouldBe(M(10));
        first.Lines[0].Vat.ShouldBe(M(1.07m));

        var soFar = new Dictionary<int, ReturnedSoFar> { [1] = new(new Quantity(1), first.Total, first.VatAmount) };
        var rest = Return(sale, 2, soFar);
        rest.Total.ShouldBe(M(20));
        (first.VatAmount + rest.VatAmount).ShouldBe(sale.VatAmount);

        Should.Throw<DomainException>(() => Return(sale, 3, soFar));
    }

    [Fact]
    public void Returns_respect_the_window_the_returnable_flag_and_voided_sales()
    {
        var sale = NewSale([Line(1, 10, returnable: false), Line(1, 20)], 30);

        Should.Throw<DomainException>(() => Return(sale, 1, new Dictionary<int, ReturnedSoFar>()));
        Should.Throw<DomainException>(() => Return(sale, 1, new Dictionary<int, ReturnedSoFar>(), line: 2, at: Now.AddDays(31)));
        Return(sale, 1, new Dictionary<int, ReturnedSoFar>(), line: 2, at: Now.AddDays(30)).Total.ShouldBe(M(20));

        sale.MarkVoided(Guid.CreateVersion7());
        Should.Throw<DomainException>(() => Return(sale, 1, new Dictionary<int, ReturnedSoFar>(), line: 2));
    }

    [Theory]
    [InlineData("123456789", "123-456-789")]
    [InlineData("123-456-789-00000", "123-456-789-00000")]
    [InlineData("123 456 789 000", "123-456-789-000")]
    public void Tins_are_normalised(string input, string expected) => TerminalRegistration.TinText(input, "TIN").ShouldBe(expected);

    [Fact]
    public void Registration_is_complete_only_with_every_printed_field()
    {
        var details = new TerminalRegistrationDetails("Store", "Address", true, "123456789-00000", null, "Owner", "Address", "123456789",
            "ACC-1", null, null, "PTU-1", new DateOnly(2027, 1, 1), "MIN-1", "SN-1", null);
        var reg = new TerminalRegistration(Guid.CreateVersion7(), Tenant, Branch, Device, details, Now, Now, User);
        reg.IsComplete.ShouldBeTrue();

        new TerminalRegistration(Guid.CreateVersion7(), Tenant, Branch, Device, details with { Min = "" }, Now, Now, User).IsComplete.ShouldBeFalse();
        new TerminalRegistration(Guid.CreateVersion7(), Tenant, Branch, Device, details, Now, Now, User, cleared: true).IsComplete.ShouldBeFalse();
    }

    [Fact]
    public void Default_settings_have_sc_and_pwd_on_and_the_others_off()
    {
        var s = ComplianceSettings.Default;
        s.Validate();
        s.Active(new DateOnly(2026, 12, 13)).Select(r => r.Code).ShouldBe(["SC", "PWD"]);
        s.BuyerDetailsThreshold.ShouldBe(1000m);
        s.ReturnWindowDays.ShouldBe(30);
    }

    private static SaleReturn Return(Sale sale, decimal qty, IReadOnlyDictionary<int, ReturnedSoFar> soFar, int line = 1, DateTimeOffset? at = null) =>
        new(Guid.CreateVersion7(), Branch, Device, User, "RET-1-000001", "0000000001", sale, [new ReturnLineDraft(line, new Quantity(qty), true)],
            soFar, "CASH", "Cash", "Wrong item", 30, at ?? Now.AddHours(1), User);

    [Fact]
    public void A_pro_rata_group_discounts_only_the_beneficiaries_share_and_keeps_the_totals_whole()
    {
        var request = Sc() with { Split = GroupSplit.ProRata, Beneficiaries = 1, Diners = 4, BnpcPercent = 0 };

        var (lines, totals) = SaleMath.Compute([Line(1, 120, qualified: true), Line(1, 25, qualified: true), Line(1, 30)], Money.Zero, request);

        lines[0].SpecialShare.ShouldBe(0.25m);
        lines[0].VatExemption.Amount.ShouldBe(3.21m);   // ₱30 share → ₱26.79
        lines[0].SpecialDiscount.Amount.ShouldBe(5.36m);
        lines[2].SpecialKind.ShouldBeNull();
        (totals.VatableSales.Amount + totals.Vat.Amount + totals.VatExemptSales.Amount + totals.ZeroRatedSales.Amount).ShouldBe(totals.Total.Amount);
        totals.Total.Amount.ShouldBe(175m - totals.SpecialDiscounts.Amount - totals.VatExemptions.Amount);
    }

    [Fact]
    public void Picked_quantities_split_the_discount_per_beneficiary_and_more_than_the_line_is_refused()
    {
        var request = Sc() with { Split = GroupSplit.PickItems, Beneficiaries = 2, BnpcPercent = 0 };
        var adobo = Line(2, 60, qualified: true) with { Picks = [new SpecialPick(0, 1), new SpecialPick(1, 1)] };
        var tea = Line(1, 25, qualified: true) with { Picks = [new SpecialPick(1, 1)] };
        var rice = Line(1, 15, qualified: true); // not ticked: full price

        var (lines, totals) = SaleMath.Compute([adobo, tea, rice], Money.Zero, request);
        var shares = SaleMath.SplitByBeneficiary([adobo, tea, rice], lines, request);

        lines[2].SpecialKind.ShouldBeNull();
        shares.Sum(x => x.SpecialDiscount.Amount).ShouldBe(totals.SpecialDiscounts.Amount);
        shares[1].SpecialDiscount.Amount.ShouldBeGreaterThan(shares[0].SpecialDiscount.Amount);
        Should.Throw<DomainException>(() => SaleMath.Compute([adobo with { Picks = [new SpecialPick(0, 3)] }], Money.Zero, request));
        Should.Throw<DomainException>(() => SaleMath.Compute([adobo with { Picks = [new SpecialPick(2, 1)] }], Money.Zero, request));
        Should.Throw<DomainException>(() => SaleMath.Compute([adobo], Money.Zero, Sc()));
    }

    [Fact]
    public void The_service_charge_line_takes_no_sale_discount_and_no_special_discount()
    {
        var charge = Line(1, 10, qualified: true) with { ServiceCharge = true, PriceSource = LinePriceSource.ServiceCharge };

        var (lines, totals) = SaleMath.Compute([Line(1, 100), charge], M(10), null);
        lines[0].SaleDiscountShare.Amount.ShouldBe(10m);
        lines[1].SaleDiscountShare.Amount.ShouldBe(0m);
        totals.Total.Amount.ShouldBe(100m);

        var (special, _) = SaleMath.Compute([Line(1, 112, qualified: true), charge], Money.Zero, Sc());
        special[1].SpecialKind.ShouldBeNull();
    }

    [Fact]
    public void A_group_bill_keeps_one_row_per_beneficiary()
    {
        var request = Sc() with { Split = GroupSplit.ProRata, Beneficiaries = 2, Diners = 3, BnpcPercent = 0 };
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        var sale = NewSale([Line(3, 100, qualified: true)], 300,
            new SaleExtras("00000001", request, a, "Lola", Group: [new GroupBeneficiary(a, "Lola"), new GroupBeneficiary(b, "Lolo")]));

        sale.Beneficiaries.Select(x => x.Name).ShouldBe(["Lola", "Lolo"]);
        sale.Beneficiaries.Sum(x => x.SpecialDiscount.Amount).ShouldBe(sale.SpecialDiscounts.Amount);
        Should.Throw<DomainException>(() => NewSale([Line(3, 100, qualified: true)], 300,
            new SaleExtras("00000002", request, a, "Lola", Group: [new GroupBeneficiary(a, "Lola"), new GroupBeneficiary(a, "Lola")])));
    }
}

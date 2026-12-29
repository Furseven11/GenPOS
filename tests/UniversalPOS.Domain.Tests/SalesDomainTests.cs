using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Domain.Tests;

public sealed class SalesDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 1, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Branch = Guid.CreateVersion7();
    private static readonly Guid Device = Guid.CreateVersion7();
    private static readonly Guid User = Guid.CreateVersion7();
    private static readonly Guid List = Guid.CreateVersion7();
    private static readonly Guid Product = Guid.CreateVersion7();
    private static readonly Guid Unit = Guid.CreateVersion7();

    private static Quantity Q(decimal v) => new(v);

    private static Money M(decimal v) => new(v);

    private static SaleLineDraft Line(decimal qty, decimal price, TaxKind kind = TaxKind.Vat, decimal rate = 0.12m, decimal discount = 0,
        decimal cost = 0, bool tracks = true) =>
        new(Product, "SKU-1", "Item", Unit, "PC", Q(qty), Q(qty), M(price), M(price), LinePriceSource.Retail, M(discount),
            Guid.CreateVersion7(), kind, rate, tracks, M(cost));

    private static TenderDraft Cash(decimal amount) => new("CASH", "Cash", true, M(amount), null);

    private static TenderDraft GCash(decimal amount) => new("GCASH", "GCash", false, M(amount), "REF123");

    private static Sale NewSale(IReadOnlyList<SaleLineDraft> lines, IReadOnlyList<TenderDraft> tenders, decimal saleDiscount = 0) =>
        new(Guid.CreateVersion7(), Tenant, Branch, Device, User, "SAL-1-000001", PriceMode.Auto, null, lines, M(saleDiscount), tenders, Now, null);

    private static PriceBreak Break(decimal min, decimal? price, DateTimeOffset from) =>
        new(Guid.CreateVersion7(), Tenant, List, Product, Unit, Q(min), price is null ? null : M(price.Value), from, from, null);

    [Fact]
    public void Breaks_in_force_take_the_latest_row_per_quantity_and_drop_removed_ones()
    {
        var rows = new[]
        {
            Break(10, 1200, Now.AddDays(-5)),
            Break(10, 1150, Now.AddDays(-1)),
            Break(50, 1120, Now.AddDays(-1)),
            Break(100, 1100, Now.AddDays(-2)),
            Break(100, null, Now.AddDays(-1)),
            Break(5, 1180, Now.AddDays(1)),
        };

        var active = PriceBreaks.InForce(rows, Now);

        active.Select(b => (b.MinQuantity.Value, b.Price.Amount)).ShouldBe([(10m, 1150m), (50m, 1120m)]);
    }

    [Theory]
    [InlineData(9, PriceMode.Auto, 1250, LinePriceSource.Retail)]
    [InlineData(10, PriceMode.Auto, 1150, LinePriceSource.Break)]
    [InlineData(49, PriceMode.Auto, 1150, LinePriceSource.Break)]
    [InlineData(50, PriceMode.Auto, 1120, LinePriceSource.Break)]
    [InlineData(1, PriceMode.WholesaleAll, 1150, LinePriceSource.WholesaleAll)]
    public void Auto_applies_the_highest_break_reached_and_wholesale_all_the_first(decimal qty, PriceMode mode, decimal expected,
        LinePriceSource source)
    {
        var breaks = new[] { new ActiveBreak(Q(10), M(1150)), new ActiveBreak(Q(50), M(1120)) };

        var (price, src) = PriceBreaks.Apply(M(1250), breaks, Q(qty), mode);

        price.ShouldBe(M(expected));
        src.ShouldBe(source);
    }

    [Theory]
    [InlineData(10, PriceMode.Auto, 1140, LinePriceSource.Retail)] // the branch's own price is below the first break
    [InlineData(50, PriceMode.Auto, 1120, LinePriceSource.Break)]
    [InlineData(1, PriceMode.WholesaleAll, 1140, LinePriceSource.Retail)]
    public void A_break_never_costs_more_than_the_normal_price(decimal qty, PriceMode mode, decimal expected, LinePriceSource source)
    {
        var breaks = new[] { new ActiveBreak(Q(10), M(1150)), new ActiveBreak(Q(50), M(1120)) };

        PriceBreaks.Apply(M(1140), breaks, Q(qty), mode).ShouldBe((M(expected), source));
        PriceBreaks.Cheaper(breaks, M(1140)).ShouldBe([breaks[1]]);
        PriceBreaks.Apply(M(1150), breaks, Q(10), mode).ShouldBe((M(1150), LinePriceSource.Retail)); // the same price is not a discount
    }

    [Fact]
    public void No_breaks_means_retail_even_in_wholesale_all() =>
        PriceBreaks.Apply(M(50), [], Q(100), PriceMode.WholesaleAll).ShouldBe((M(50), LinePriceSource.Retail));

    [Fact]
    public void Price_breaks_need_a_positive_quantity_and_price()
    {
        Should.Throw<DomainException>(() => Break(0, 10, Now));
        Should.Throw<DomainException>(() => Break(1, 0, Now));
    }

    [Theory]
    [InlineData(250, 10, true, 25)]
    [InlineData(250, 20, false, 20)]
    [InlineData(99.99, 12.5, true, 12.50)]
    public void Discounts_are_amounts_or_percent_rounded_to_centavos(decimal baseAmount, decimal value, bool percent, decimal expected) =>
        SaleMath.Discount(M(baseAmount), value, percent).ShouldBe(M(expected));

    [Fact]
    public void A_discount_cannot_exceed_the_amount_or_100_percent()
    {
        Should.Throw<DomainException>(() => SaleMath.Discount(M(10), 11, false));
        Should.Throw<DomainException>(() => SaleMath.Discount(M(10), 101, true));
        Should.Throw<DomainException>(() => SaleMath.Discount(M(10), -1, false));
    }

    [Fact]
    public void Vat_is_taken_out_of_vat_inclusive_prices_and_exempt_lines_are_separate()
    {
        // 2 × 56 = 112 VAT-inclusive at 12 % → VAT 12, VATable 100. Rice 2.5 KG × 50 = 125 exempt.
        var (_, totals) = SaleMath.Compute([Line(2, 56), Line(2.5m, 50, TaxKind.VatExempt, 0)], Money.Zero);

        totals.Total.ShouldBe(M(237));
        totals.Vat.ShouldBe(M(12));
        totals.VatableSales.ShouldBe(M(100));
        totals.VatExemptSales.ShouldBe(M(125));
        totals.ZeroRatedSales.ShouldBe(Money.Zero);
    }

    [Fact]
    public void The_sale_discount_is_shared_by_line_amount_and_adds_up_exactly()
    {
        var (lines, totals) = SaleMath.Compute([Line(1, 10), Line(1, 10), Line(1, 10)], M(10));

        lines.Select(l => l.SaleDiscountShare.Amount).ShouldBe([3.33m, 3.33m, 3.34m]);
        lines.Sum(l => l.Net.Amount).ShouldBe(20m);
        totals.Total.ShouldBe(M(20));
        totals.SaleDiscount.ShouldBe(M(10));
    }

    [Fact]
    public void Line_discount_reduces_the_line_before_vat()
    {
        var (lines, totals) = SaleMath.Compute([Line(1, 112, discount: 11.2m)], Money.Zero);

        lines[0].Net.ShouldBe(M(100.8m));
        lines[0].Vat.ShouldBe(M(10.8m));
        totals.LineDiscounts.ShouldBe(M(11.2m));
    }

    [Fact]
    public void Cash_beyond_the_total_is_change()
    {
        var sale = NewSale([Line(3, 45.5m)], [Cash(200)]);

        sale.Total.ShouldBe(M(136.5m));
        sale.Tendered.ShouldBe(M(200));
        sale.Change.ShouldBe(M(63.5m));
        sale.Payments.Single().Amount.ShouldBe(M(136.5m));
        sale.Status.ShouldBe(SaleStatus.Completed);
    }

    [Fact]
    public void Split_payment_applies_non_cash_first_then_cash_with_change()
    {
        var sale = NewSale([Line(1, 1000)], [Cash(500), GCash(600)]);

        sale.Payments.Select(p => (p.MethodCode, p.Amount.Amount, p.Change.Amount)).ShouldBe([("GCASH", 600m, 0m), ("CASH", 400m, 100m)]);
        sale.Change.ShouldBe(M(100));
    }

    [Fact]
    public void Non_cash_more_than_due_or_too_little_money_is_refused()
    {
        Should.Throw<DomainException>(() => NewSale([Line(1, 100)], [GCash(150)])).Message.ShouldContain("more than the amount due");
        Should.Throw<DomainException>(() => NewSale([Line(1, 100)], [Cash(99)])).Message.ShouldContain("still due");
    }

    [Fact]
    public void A_sale_needs_lines_with_positive_quantities()
    {
        Should.Throw<DomainException>(() => NewSale([], [Cash(1)]));
        Should.Throw<DomainException>(() => NewSale([Line(0, 1)], [Cash(1)]));
    }

    [Fact]
    public void Lines_keep_snapshots_and_cost_for_stock_items_only()
    {
        var sale = NewSale([Line(2, 60, cost: 41.255m), Line(1, 30, tracks: false, cost: 10)], [Cash(150)]);

        sale.Lines[0].CostAmount.ShouldBe(M(82.51m));
        sale.Lines[1].CostAmount.ShouldBe(Money.Zero);
        sale.Lines[0].LineNumber.ShouldBe(1);
        sale.CostTotal.ShouldBe(M(82.51m));
    }

    [Fact]
    public void A_sale_is_voided_once()
    {
        var sale = NewSale([Line(1, 10)], [Cash(10)]);
        var voidId = Guid.CreateVersion7();

        sale.MarkVoided(voidId);

        sale.Status.ShouldBe(SaleStatus.Voided);
        sale.VoidId.ShouldBe(voidId);
        Should.Throw<DomainException>(() => sale.MarkVoided(Guid.CreateVersion7()));
    }

    [Fact]
    public void Default_sales_settings_have_cash_and_e_wallets_with_references()
    {
        var s = SalesSettings.Default;

        s.Method("CASH")!.IsCash.ShouldBeTrue();
        s.Method("GCASH")!.RequiresReference.ShouldBeTrue();
        s.Method("OTHER")!.RequiresReference.ShouldBeFalse();
        s.DiscountLimitPercent.ShouldBe(10m);
    }

    [Fact]
    public void Sales_permissions_are_in_catalogue_version_4_and_cashiers_can_sell()
    {
        Permissions.CatalogVersion.ShouldBeGreaterThanOrEqualTo(4);
        Permissions.All.Where(p => p.Key.StartsWith("sales.", StringComparison.Ordinal)).ShouldAllBe(p => p.Since >= 4);
        var cashier = SystemRoles.Defaults.Single(r => r.Code == SystemRoles.Cashier).Permissions;
        cashier.ShouldContain(Permissions.SalesSell);
        cashier.ShouldNotContain(Permissions.SalesVoid);
    }

    [Fact]
    public void Product_photo_is_a_plain_file_name()
    {
        var p = new Product(Guid.CreateVersion7(), Tenant, "RICE-1", "Rice", null, ProductType.Stock, Unit, Guid.CreateVersion7(), null, null,
            false, Now);

        p.SetImage("abc.jpg", Now);
        p.ImageFile.ShouldBe("abc.jpg");
        Should.Throw<DomainException>(() => p.SetImage("../x.jpg", Now));
        p.SetImage(null, Now);
        p.ImageFile.ShouldBeNull();
    }
}

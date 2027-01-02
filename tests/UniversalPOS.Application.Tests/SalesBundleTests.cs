using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Application.Tests;

/// <summary>Bundle prices (docs/SPRINT-50.md): the owner's feed at ₱44 per KG, 25 KG for ₱1,020 and 50 KG for ₱2,030.</summary>
public sealed partial class SalesTests
{
    private async Task<Guid> FeedAsync(string tax = DefaultTaxCategories.Vat)
    {
        var id = await Products.CreateAsync(new CreateProductCommand("FEED", "Feed", null, ProductType.Stock, Unit("KG"), Tax(tax), null, null, true, null, 44m));
        await Deliver(id, Unit("KG"), 500, 36m);
        await Setup.SetPriceBreaksAsync(new SetPriceBreaksCommand(id, Unit("KG"), [new(25, 1020, true), new(50, 2030, true)]));
        return id;
    }

    private Task<PricedCart> KilosAsync(Guid id, decimal kilos, decimal discount = 0, bool percent = false, PriceMode mode = PriceMode.Auto) =>
        Till.PriceAsync(new CartInput(mode, [new CartLineInput(id, Unit("KG"), kilos, null, discount, percent)]));

    [Fact]
    public async Task A_bundle_is_charged_for_exactly_its_quantity_and_the_rest_at_the_normal_price()
    {
        await SetUpAsync();
        var feed = await FeedAsync();

        foreach (var (kilos, total) in new[]
                 {
                     (1m, 44m), (24m, 1056m), (24.999m, 1099.96m), (25m, 1020m), (26m, 1064m), (28m, 1152m), (25.5m, 1042m), (49m, 2076m), (50m, 2030m), (51m, 2074m),
                     (75m, 3050m), (76m, 3094m), (100m, 4060m), (126m, 5124m),
                 })
        {
            (await KilosAsync(feed, kilos)).Total.ShouldBe(total, $"{kilos} KG");
        }

        (await KilosAsync(feed, 1, mode: PriceMode.WholesaleAll)).Total.ShouldBe(44m); // Wholesale all is not for bundles
        (await KilosAsync(feed, 26, mode: PriceMode.WholesaleAll)).Total.ShouldBe(1064m);
        var line = (await KilosAsync(feed, 126)).Lines.Single();
        BundleWords.Of(line.Parts!, line.UnitCode).ShouldBe("2 × 50 KG at ₱2,030.00 + 25 KG for ₱1,020.00 + 1 KG × ₱44.00");
        line.BreakHint.ShouldBe("25 for ₱1,020 · 50 for ₱2,030");
        (await Till.ListTilesAsync("Feed", null)).Single().BreakHint.ShouldBe("KG 25 for ₱1,020 · 50 for ₱2,030");
    }

    [Fact]
    public async Task The_sale_keeps_each_price_on_its_own_line_and_a_return_gives_back_what_was_paid()
    {
        await SetUpAsync();
        var feed = await FeedAsync();

        var result = await Checkout.CompleteAsync(new CompleteSaleCommand(Cart(new CartLineInput(feed, Unit("KG"), 26)), [Cash(1100)]));

        (result.Total, result.Change).ShouldBe((1064m, 36m));
        var sale = Store.Sales.Single();
        sale.Lines.Select(l => (l.Quantity.Value, l.Gross.Amount, l.PriceSource)).ShouldBe([(25m, 1020m, LinePriceSource.Bundle), (1m, 44m, LinePriceSource.Retail)]);
        (sale.VatableSales.Amount + sale.VatAmount.Amount).ShouldBe(1064m);
        OnHand(feed).ShouldBe(474m);
        var paper = string.Join('\n', ReceiptBuilder.ToText(await Checkout.GetReceiptAsync(sale.Id, PaperWidth.Mm58)));
        paper.ShouldContain("\n  25 KG promo" + new string(' ', 11) + "1,020.00");
        paper.ShouldContain("\n  1 KG x 44.00" + new string(' ', 13) + "44.00");
        paper.ShouldContain("Items: 26");
        (await Queries.GetAsync(sale.Id)).Lines[0].BundleText.ShouldBe("25 KG for ₱1,020.00");

        var returns = _app.Get<ReturnHandler>();
        async Task<decimal> Back(int line, decimal kilos) =>
            (await returns.ReturnAsync(new ReturnSaleCommand(sale.Id, [new ReturnLineInput(line, kilos, true)], "CASH", "Changed mind"))).Refund;
        (await Back(2, 1)).ShouldBe(44m);
        (await Back(1, 10)).ShouldBe(408m);
        (await Back(1, 15)).ShouldBe(612m); // all of it together: 1,064
        OnHand(feed).ShouldBe(500m);
    }

    [Fact]
    public async Task Discounts_are_shared_over_the_parts_to_the_centavo()
    {
        await SetUpAsync();
        var feed = await FeedAsync();

        (await KilosAsync(feed, 26, 10.01m)).Total.ShouldBe(1053.99m);
        (await KilosAsync(feed, 26, 5m, percent: true)).Total.ShouldBe(1010.80m);
        var cart = new CartInput(PriceMode.Auto, [new CartLineInput(feed, Unit("KG"), 26, null, 10.01m, false)], 100m);
        (await Checkout.CompleteAsync(new CompleteSaleCommand(cart, [Cash(1000)]))).Total.ShouldBe(953.99m);
        var sale = Store.Sales.Single();
        sale.Lines.Sum(l => l.LineDiscount.Amount).ShouldBe(10.01m);
        sale.Lines.Sum(l => l.Net.Amount).ShouldBe(953.99m);

        // A price changed by the cashier is the price of all of it.
        (await Till.PriceAsync(Cart(new CartLineInput(feed, Unit("KG"), 26, 40m)))).Total.ShouldBe(1040m);
    }

    [Fact]
    public async Task Senior_discounts_come_off_every_part()
    {
        await SetUpAsync();
        var feed = await FeedAsync();
        var cart = Cart(new CartLineInput(feed, Unit("KG"), 26)) with { Special = Senior() };
        await Products.SetComplianceFlagsAsync(new SetProductComplianceFlagsCommand(feed, true, false, true));
        var senior = await Till.PriceAsync(cart);
        (senior.Total, senior.Lines.Single().Net, senior.Lines.Single().HasSpecial).ShouldBe((760m, 760m, true)); // 1,064 / 1.12 less 20%
        (await Checkout.CompleteAsync(new CompleteSaleCommand(cart, [Cash(760)]))).Total.ShouldBe(760m);

        await Products.SetComplianceFlagsAsync(new SetProductComplianceFlagsCommand(feed, false, true, true));
        (await Till.PriceAsync(cart)).Total.ShouldBe(1010.80m); // less 5%
    }

    [Fact]
    public async Task Peso_amounts_buy_bundles_first()
    {
        await SetUpAsync();
        var feed = await FeedAsync();

        foreach (var (pesos, kilos) in new[] { (44m, 1m), (1020m, 25m), (1064m, 26m), (3050m, 75m), (1019m, 23.159m) })
        {
            (await Till.QuantityForAmountAsync(feed, Unit("KG"), pesos)).ShouldBe(kilos);
        }
    }

    [Fact]
    public async Task A_total_that_does_not_divide_stays_exact_also_for_large_bundles()
    {
        await SetUpAsync();
        var feed = await FeedAsync();
        _app.Clock.Advance(TimeSpan.FromMinutes(1));
        await Setup.SetPriceBreaksAsync(new SetPriceBreaksCommand(feed, Unit("KG"), [new(3, 100, true), new(300, 9999.99m, true)]));

        (await KilosAsync(feed, 9)).Total.ShouldBe(300m);
        (await KilosAsync(feed, 300)).Total.ShouldBe(9999.99m);
        (await KilosAsync(feed, 304)).Total.ShouldBe(10143.99m);
        (await Setup.GetPriceBreaksAsync(feed)).Single(u => u.UnitCode == "KG").Breaks.ShouldBe([new PriceBreakInput(3, 100, true), new PriceBreakInput(300, 9999.99m, true)]);
    }

    [Fact]
    public async Task Changing_the_kind_replaces_the_price_and_the_two_kinds_are_not_mixed()
    {
        await SetUpAsync();
        var feed = await FeedAsync();
        Task Set(params PriceBreakInput[] rows) => Setup.SetPriceBreaksAsync(new SetPriceBreaksCommand(feed, Unit("KG"), rows));

        (await Should.ThrowAsync<ValidationException>(() => Set(new(25, 1020, true), new(50, 40)))).Message.ShouldContain("not both");
        (await Should.ThrowAsync<ValidationException>(() => Set(new(25, 1020, true), new(50, 2050, true)))).Message.ShouldContain("larger bundle");
        (await Should.ThrowAsync<ValidationException>(() => Set(new PriceBreakInput(25, 1020.005m, true)))).Message.ShouldContain("2 decimals");
        _app.Clock.Advance(TimeSpan.FromMinutes(1));
        await Set(new PriceBreakInput(25, 40.80m));
        (await KilosAsync(feed, 26)).Total.ShouldBe(1060.80m); // "or more" still works as before
        _app.Clock.Advance(TimeSpan.FromMinutes(1));
        await Set(new PriceBreakInput(25, 1200m, true));
        (await KilosAsync(feed, 25)).Total.ShouldBe(1100m); // dearer than the normal price: never used
    }
}

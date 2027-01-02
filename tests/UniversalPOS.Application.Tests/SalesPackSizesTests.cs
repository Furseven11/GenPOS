using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Tests;

/// <summary>A sack of 25 KG and a sack of 50 KG of one product (docs/SPRINT-53.md).</summary>
public sealed partial class SalesTests
{
    [Fact]
    public async Task One_product_sells_two_sizes_of_a_sack_each_at_its_own_price_from_one_stock()
    {
        await SetUpAsync();
        var feed = await Products.CreateAsync(new CreateProductCommand("FEED", "Feed", null, ProductType.Stock, Unit("KG"), Tax("VAT"), null, null, true, null, 47m));
        await Products.AddPackSizeAsync(new AddPackSizeCommand(feed, Unit("SACK"), 50));
        await Products.AddPackSizeAsync(new AddPackSizeCommand(feed, Unit("SACK"), 25));
        await Products.AddPackSizeAsync(new AddPackSizeCommand(feed, Unit("KG"), 0.5m));
        (await Should.ThrowAsync<ValidationException>(() => Products.AddPackSizeAsync(new AddPackSizeCommand(feed, Unit("SACK"), 25)))).Message.ShouldBe("The product already has SACK 25 KG.");
        var (small, half) = (Store.Units.Single(u => u.Code == "SACK-25-KG"), Store.Units.Single(u => u.Code == "PACK-0-5-KG"));
        small.Id.ShouldBe(SeedIds.Unit(Store.Tenants.Single().Id, "SACK-25-KG")); // the same on every counter
        var events = Store.Outbox.Select(o => (o.EventType, o.AggregateId)).ToList();
        events.IndexOf((CatalogEvents.UnitUpserted, small.Id)).ShouldBeLessThan(events.LastIndexOf((CatalogEvents.ProductUpdated, feed)));
        var prices = _app.Get<PriceManagementHandler>();
        foreach (var (unit, price) in new[] { (Unit("SACK"), 2300m), (small.Id, 1150m), (half.Id, 25m) })
        {
            await prices.SetPriceAsync(new SetPriceCommand(feed, unit, price));
        }

        (await _app.Get<ProductLookup>().GetDetailsAsync(feed)).Units.Select(u => (u.UnitCode, u.QuantityInBase, u.Price))
            .ShouldBe([("PACK 0.5 KG", 0.5m, 25m), ("KG", 1m, 47m), ("SACK 25 KG", 25m, 1150m), ("SACK 50 KG", 50m, 2300m)]);
        (await _app.Get<CatalogSetupHandler>().ListUnitsAsync()).Where(u => u.IsSize).Select(u => u.Name).ShouldBe(["PACK 0.5 KG", "SACK 25 KG"]);

        await Deliver(feed, small.Id, 10, 1000m);
        OnHand(feed).ShouldBe(250m);
        var cart = Cart(new CartLineInput(feed, small.Id, 2), new CartLineInput(feed, Unit("SACK"), 1), new CartLineInput(feed, half.Id, 1), new CartLineInput(feed, Unit("KG"), 2));
        (await Till.PriceAsync(cart)).Lines[0].Units.Select(u => u.Code).ShouldBe(["PACK 0.5 KG", "KG", "SACK 25 KG", "SACK 50 KG"]);
        var sold = await Checkout.CompleteAsync(new CompleteSaleCommand(cart, [Cash(5000)]));
        sold.Total.ShouldBe(4719m); // 2 x 1,150 + 2,300 + 25 + 2 x 47
        OnHand(feed).ShouldBe(147.5m);
        var paper = string.Join('\n', ReceiptBuilder.ToText(await Checkout.GetReceiptAsync(sold.SaleId, PaperWidth.Mm58)));
        paper.ShouldContain("2 SACK 25 KG x 1,150.00");
        paper.ShouldContain("1 SACK 50 KG x 2,300.00");
        paper.ShouldContain("1 PACK 0.5 KG x 25.00");
        paper.Split('\n').ShouldAllBe(l => l.Length <= 32);
        InventoryQueries.OnHandText(new(feed, "FEED", "Feed", Unit("KG"), null, small.Id, 25m), 80m, Store.Units.ToDictionary(u => u.Id, u => u.Label)).ShouldBe("3 SACK 25 KG + 5 KG");
    }

    [Fact]
    public async Task A_file_can_have_the_same_pack_in_two_sizes_and_an_export_brings_them_to_another_business()
    {
        await SetUpAsync();
        var csv = _app.Get<CatalogCsvHandler>();
        const string file = "sku,name,unit,qty_in_base,price,tax\nFEED,Feed,KG,1,47,VAT\nFEED,,SACK,25,1150,\nFEED,,SACK,50,2300,\n";
        var result = await csv.ImportAsync(file);
        result.Errors.ShouldBeEmpty();
        var feed = Store.Products.Single(p => p.Sku == "FEED");
        string[] labels = ["KG", "SACK 25 KG", "SACK 50 KG"];
        feed.Units.OrderBy(u => u.QuantityInBase).Select(u => feed.UnitLabel(u.UnitId, Store.Units.ToDictionary(x => x.Id))).ShouldBe(labels);
        (await csv.ImportAsync("sku,name,unit,qty_in_base\nF2,Feed,KG,1\nF2,,SACK,25\nF2,,SACK,25\n")).Errors.Single().Message.ShouldContain("already has SACK 25 KG");

        var export = await csv.ExportAsync();
        export.ShouldContain("SACK-25-KG,25");
        (await csv.ImportAsync(export)).UnchangedProducts.ShouldBe(1);
        (await csv.ImportAsync(file)).UnchangedProducts.ShouldBe(1);

        Store.Products.Clear();
        Store.Units.RemoveAll(u => u.Code.StartsWith("SACK-", StringComparison.Ordinal));
        (await csv.ImportAsync(export)).NewProducts.ShouldBe(1);
        Store.Units.Count(u => u.Code.StartsWith("SACK-", StringComparison.Ordinal)).ShouldBe(2);
    }
}

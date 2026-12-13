using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Tests;

/// <summary>Sprint 08b: SKU suggestion, built-in brands and categories, discount records.</summary>
public sealed partial class SalesTests
{
    [Fact]
    public async Task Suggested_sku_is_one_more_than_the_highest_numeric_sku_padded_to_six_digits()
    {
        await SetUpAsync();
        (await Products.NextSkuAsync()).ShouldBe("000001");

        await CokeAsync(); // SKU "COKE" is not numeric and is ignored
        await Products.CreateAsync(new CreateProductCommand("000123", "Soap", null, ProductType.Stock, Unit("PC"),
            Tax(DefaultTaxCategories.Vat), null, null, false, null, 20m));
        await Products.CreateAsync(new CreateProductCommand("99", "Candy", null, ProductType.Stock, Unit("PC"),
            Tax(DefaultTaxCategories.Vat), null, null, false, null, 1m));

        (await Products.NextSkuAsync()).ShouldBe("000124");
    }

    [Fact]
    public async Task Built_in_brands_and_categories_are_added_once_and_never_duplicate_a_users_own()
    {
        Store.Settings.Remove(CatalogSeeder.BuiltInListsVersionKey);
        await SetUpAsync();

        var brandCount = BuiltInCatalog.Brands.Count;
        var categoryCount = BuiltInCatalog.Categories.Sum(c => 1 + c.Children.Length);
        Store.Brands.Count.ShouldBe(brandCount);
        Store.Categories.Count.ShouldBe(categoryCount);
        Store.Brands.Select(b => b.Name.ToUpperInvariant()).Distinct().Count().ShouldBe(brandCount);
        Store.Categories.Single(c => c.Name == "Hog feeds").ParentId.ShouldBe(Store.Categories.Single(c => c.Name == "Animal feeds").Id);

        // Hide a brand, then run the start-up upgrade again: nothing is re-added or re-activated.
        var setup = _app.Get<CatalogSetupHandler>();
        var lucky = Store.Brands.Single(b => b.Name == "Lucky Me!");
        lucky.SetActive(false, _app.Clock.UtcNow);
        await _app.Get<StartupUpgradeHandler>().RunAsync();
        Store.Brands.Count.ShouldBe(brandCount);
        lucky.IsActive.ShouldBeFalse();
        (await setup.ListBrandsAsync()).ShouldNotBeEmpty();

        // Same fixed ids on every device of the business.
        lucky.Id.ShouldBe(SeedIds.For(lucky.TenantId, "brand:Lucky Me!"));
    }

    [Fact]
    public async Task Discount_customer_name_and_id_are_kept_encrypted_and_masked_and_only_when_a_discount_was_given()
    {
        await SetUpAsync();
        var coke = await CokeAsync();

        var discounted = await Checkout.CompleteAsync(new CompleteSaleCommand(
            Cart(new CartLineInput(coke, Unit("PC"), 1, Discount: 10, DiscountPercent: true)), [Cash(100.80m)],
            DiscountRecipient: new DiscountRecipientInput(" Juan Cruz ", "emp-00451234")));
        var sale = Store.Sales.Single(s => s.Id == discounted.SaleId);
        sale.DiscountRecipientName.ShouldBe("Juan Cruz");
        sale.DiscountRecipientIdLast4.ShouldBe("1234");
        sale.DiscountRecipientIdProtected.ShouldNotBeNull();
        sale.DiscountRecipientIdProtected.ShouldNotContain("EMP-00451234");
        (await Queries.GetAsync(sale.Id)).DiscountRecipient.ShouldBe("Juan Cruz · ID ••••1234");
        System.Text.Json.JsonSerializer.Serialize(Store.Outbox.Select(o => o.Payload).ToList()).ShouldNotContain("00451234");

        var nameOnly = await Checkout.CompleteAsync(new CompleteSaleCommand(
            Cart(new CartLineInput(coke, Unit("PC"), 1, Discount: 5)), [Cash(107)], DiscountRecipient: new DiscountRecipientInput("Ana", null)));
        (await Queries.GetAsync(nameOnly.SaleId)).DiscountRecipient.ShouldBe("Ana");

        var noDiscount = await Checkout.CompleteAsync(new CompleteSaleCommand(
            Cart(new CartLineInput(coke, Unit("PC"), 1)), [Cash(112)], DiscountRecipient: new DiscountRecipientInput("Ignored", "123")));
        Store.Sales.Single(s => s.Id == noDiscount.SaleId).DiscountRecipientName.ShouldBeNull();
        (await Queries.GetAsync(noDiscount.SaleId)).DiscountRecipient.ShouldBeNull();
    }
}

public sealed class ProductLabelTests
{
    [Theory]
    [InlineData("4800016644306", "EAN13")]
    [InlineData("4800016644307", "CODE128")] // wrong check digit
    [InlineData("COLA-330", "CODE128")]
    [InlineData(null, "CODE128")]
    public void Symbology_is_ean13_only_for_valid_13_digit_codes(string? code, string expected) =>
        ProductLabels.SymbologyOf(code).ShouldBe(expected);

    [Fact]
    public void Label_document_has_name_price_barcode_qr_and_sku_per_product()
    {
        var a = new ProductLabel(Guid.NewGuid(), "Coke 1.5L", "000001", "4800016644306", "EAN13", 112m, "PC");
        var b = new ProductLabel(Guid.NewGuid(), "Loose rice", "000002", null, "CODE128", null, "KG");
        var doc = ProductLabels.ToReceipt([a, b], Abstractions.Hardware.PaperWidth.Mm58, LabelCodeStyle.Both);

        doc.PaperWidth.ShouldBe(Abstractions.Hardware.PaperWidth.Mm58);
        doc.Lines.OfType<Abstractions.Hardware.ReceiptBarcodeLine>().Single().ShouldBe(new Abstractions.Hardware.ReceiptBarcodeLine("4800016644306", "EAN13"));
        doc.Lines.OfType<Abstractions.Hardware.ReceiptQrLine>().Single().Data.ShouldBe("4800016644306");
        var text = Sales.ReceiptBuilder.ToText(doc);
        text.ShouldContain(t => t.Contains("P112.00 / PC"));
        text.ShouldContain(t => t.Contains("No price"));
        text.ShouldContain(t => t.Contains("SKU 000002"));
    }

    [Theory]
    [InlineData(LabelCodeStyle.Barcode, 1, 0)]
    [InlineData(LabelCodeStyle.QrCode, 0, 1)]
    [InlineData(LabelCodeStyle.Both, 1, 1)]
    public void Label_style_chooses_bars_qr_or_both(LabelCodeStyle style, int bars, int qr)
    {
        var a = new ProductLabel(Guid.NewGuid(), "Coke 1.5L", "000001", "4800016644306", "EAN13", 112m, "PC");
        var doc = ProductLabels.ToReceipt([a], Abstractions.Hardware.PaperWidth.Mm80, style);
        doc.Lines.OfType<Abstractions.Hardware.ReceiptBarcodeLine>().Count().ShouldBe(bars);
        doc.Lines.OfType<Abstractions.Hardware.ReceiptQrLine>().Count().ShouldBe(qr);
    }
}

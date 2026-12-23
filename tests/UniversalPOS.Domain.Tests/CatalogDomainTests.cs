using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;

namespace UniversalPOS.Domain.Tests;

public class CatalogDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 1, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Pc = Guid.CreateVersion7();
    private static readonly Guid Box = Guid.CreateVersion7();
    private static readonly Guid Vat = Guid.CreateVersion7();

    private static Product NewProduct(string sku = "coke-330", string name = "Coca-Cola 330 ml can") =>
        new(Guid.CreateVersion7(), Tenant, sku, name, null, ProductType.Stock, Pc, Vat, null, null, false, Now);

    [Theory]
    [InlineData("4800016644764")] // EAN-13
    [InlineData("96385074")] // EAN-8
    [InlineData("036000291452")] // UPC-A
    [InlineData("ABC-123")] // Code 128 text
    public void Valid_barcodes_are_accepted(string code) => BarcodeRules.Normalize(code).ShouldBe(code.ToUpperInvariant());

    [Theory]
    [InlineData("4800016644765")]
    [InlineData("96385075")]
    [InlineData("036000291453")]
    public void Wrong_gtin_check_digits_are_refused(string code) =>
        Should.Throw<DomainException>(() => BarcodeRules.Normalize(code)).Message.ShouldContain("check digit");

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("ñ123")]
    public void Malformed_barcodes_are_refused(string code) => Should.Throw<DomainException>(() => BarcodeRules.Normalize(code));

    [Fact]
    public void In_store_ean13_has_a_valid_check_digit_and_prefix()
    {
        var code = BarcodeRules.InStoreEan13(20, 42);
        code.Length.ShouldBe(13);
        code.ShouldStartWith("20");
        BarcodeRules.HasValidCheckDigit(code).ShouldBeTrue();
        Should.Throw<DomainException>(() => BarcodeRules.InStoreEan13(19, 1));
    }

    [Fact]
    public void Sku_is_upper_case_and_validated()
    {
        NewProduct().Sku.ShouldBe("COKE-330");
        Should.Throw<DomainException>(() => NewProduct(sku: "has space"));
        Should.Throw<DomainException>(() => NewProduct(sku: new string('A', 31)));
    }

    [Fact]
    public void Receipt_name_defaults_to_the_first_32_characters()
    {
        var p = NewProduct(name: "Very long product name that will not fit on a receipt line");
        p.ReceiptName.Length.ShouldBeLessThanOrEqualTo(Product.ReceiptNameMaxLength);
        p.Name.ShouldStartWith(p.ReceiptName);
    }

    [Fact]
    public void Search_key_is_lower_case_without_accents()
    {
        var p = NewProduct(name: "Piña  Colada MIX");
        p.SearchKey.ShouldContain("pina colada mix");
        p.SearchKey.ShouldContain("coke-330");
    }

    [Fact]
    public void Base_unit_is_always_present_and_pack_sizes_need_a_positive_quantity()
    {
        var p = NewProduct();
        p.QuantityInBase(Pc).ShouldBe(Quantity.One);
        Should.Throw<DomainException>(() => p.AddPackSize(Box, Quantity.Zero, Now));
        p.AddPackSize(Box, new Quantity(24), Now);
        p.QuantityInBase(Box).ShouldBe(new Quantity(24));
        Should.Throw<DomainException>(() => p.AddPackSize(Box, new Quantity(12), Now));
        Should.Throw<DomainException>(() => p.RemovePackSize(Pc, Now));
    }

    [Fact]
    public void Barcodes_need_a_unit_of_the_product_and_block_removing_that_unit()
    {
        var p = NewProduct();
        Should.Throw<DomainException>(() => p.AddBarcode("4800016644764", Box, Now));
        p.AddPackSize(Box, new Quantity(24), Now);
        p.AddBarcode("4800016644764", Box, Now);
        Should.Throw<DomainException>(() => p.AddBarcode("4800016644764", Pc, Now));
        Should.Throw<DomainException>(() => p.RemovePackSize(Box, Now));
        p.RemoveBarcode("4800016644764", Now);
        p.RemovePackSize(Box, Now);
        p.Units.Count.ShouldBe(1);
    }

    [Fact]
    public void Every_change_bumps_the_row_version()
    {
        var p = NewProduct();
        var v = p.RowVersion;
        p.Update("Coke", null, ProductType.Stock, Vat, null, null, true, Now);
        p.SetActive(false, Now);
        p.RowVersion.ShouldBe(v + 2);
        p.IsActive.ShouldBeFalse();
    }

    [Fact]
    public void Categories_are_at_most_three_levels_and_move_only_without_children()
    {
        var a = new Category(Guid.CreateVersion7(), Tenant, "Beverages", null, Now);
        var b = new Category(Guid.CreateVersion7(), Tenant, "Soft drinks", a, Now);
        var c = new Category(Guid.CreateVersion7(), Tenant, "Cola", b, Now);
        c.Depth.ShouldBe(3);
        Should.Throw<DomainException>(() => new Category(Guid.CreateVersion7(), Tenant, "Too deep", c, Now));
        Should.Throw<DomainException>(() => b.Move(null, hasChildren: true, Now));
        c.Move(a, hasChildren: false, Now);
        c.Depth.ShouldBe(2);
        Should.Throw<DomainException>(() => a.Move(a, hasChildren: false, Now));
    }

    [Fact]
    public void Units_check_decimal_places()
    {
        var kg = new UnitOfMeasure(Guid.CreateVersion7(), Tenant, "kg", "Kilogram", 3, Now);
        kg.Code.ShouldBe("KG");
        kg.Allows(new Quantity(1.25m)).ShouldBeTrue();
        kg.Allows(new Quantity(1.2345m)).ShouldBeFalse();
        Should.Throw<DomainException>(() => new UnitOfMeasure(Guid.CreateVersion7(), Tenant, "X", "X", 4, Now));
    }

    [Fact]
    public void Tax_rate_in_force_follows_effective_date()
    {
        var cat = Guid.CreateVersion7();
        var old = new TaxRate(Guid.CreateVersion7(), Tenant, cat, 0.10m, Now.AddYears(-10), Now);
        var current = new TaxRate(Guid.CreateVersion7(), Tenant, cat, 0.12m, Now.AddYears(-1), Now);
        var future = new TaxRate(Guid.CreateVersion7(), Tenant, cat, 0.15m, Now.AddDays(30), Now);
        TaxRate.InForce([old, current, future], Now)!.Rate.ShouldBe(0.12m);
        TaxRate.InForce([future], Now).ShouldBeNull();
        Should.Throw<DomainException>(() => new TaxRate(Guid.CreateVersion7(), Tenant, cat, 12m, Now, Now));
    }

    [Fact]
    public void Price_resolution_prefers_the_store_list_and_respects_effective_dates()
    {
        var product = Guid.CreateVersion7();
        var defaultList = Guid.CreateVersion7();
        var storeList = Guid.CreateVersion7();
        ProductPrice Price(Guid list, decimal amount, DateTimeOffset from) =>
            new(Guid.CreateVersion7(), Tenant, list, product, Pc, new Money(amount), from, Now, null);

        var prices = new List<ProductPrice>
        {
            Price(defaultList, 20m, Now.AddDays(-10)),
            Price(defaultList, 22m, Now.AddDays(5)),
        };
        var resolved = PriceResolver.Resolve(prices, defaultList, storeList, Now)!;
        resolved.Amount.ShouldBe(new Money(20m));
        resolved.Source.ShouldBe(PriceSource.DefaultList);
        PriceResolver.Resolve(prices, defaultList, storeList, Now.AddDays(6))!.Amount.ShouldBe(new Money(22m));
        PriceResolver.Scheduled(prices, defaultList, Now).Count.ShouldBe(1);

        prices.Add(Price(storeList, 19m, Now.AddDays(-1)));
        PriceResolver.Resolve(prices, defaultList, storeList, Now)!.Source.ShouldBe(PriceSource.StoreList);
        PriceResolver.Resolve(prices, defaultList, null, Now)!.Amount.ShouldBe(new Money(20m));

        // A store row without an amount returns the store to the default price.
        prices.Add(new ProductPrice(Guid.CreateVersion7(), Tenant, storeList, product, Pc, null, Now.AddHours(-1), Now.AddSeconds(1), null));
        PriceResolver.Resolve(prices, defaultList, storeList, Now)!.Source.ShouldBe(PriceSource.DefaultList);

        Should.Throw<DomainException>(() => Price(defaultList, -1m, Now));
    }

    [Fact]
    public void A_product_keeps_a_chosen_business_and_otherwise_follows_its_type()
    {
        var now = DateTimeOffset.UtcNow;
        var (tax, unit) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        Product Make(ProductType type) => new(Guid.CreateVersion7(), Guid.CreateVersion7(), "A1", "Item", null, type, unit, tax, null, null, false, now);
        var item = Make(ProductType.Stock);
        item.Areas.ShouldBe(BusinessArea.Store);
        item.SetGadgetDetails(Domain.Gadgets.SerialTracking.Serial, null, null, now);
        item.Areas.ShouldBe(BusinessArea.Gadgets);
        item.Update("Item", null, ProductType.Menu, tax, null, null, false, now);
        item.Areas.ShouldBe(BusinessArea.Carinderia | BusinessArea.FastFood);
        item.SetAreas(BusinessArea.Store, now);
        item.Update("Item", null, ProductType.Service, tax, null, null, false, now);
        item.Areas.ShouldBe(BusinessArea.Store);
        Should.Throw<DomainException>(() => item.SetAreas(BusinessArea.None, now));
        Should.Throw<DomainException>(() => item.SetAreas((BusinessArea)16, now));

        // A copy from the cloud: an app from before Sprint 15 says nothing about it and changes nothing.
        RemoteProduct Remote(BusinessArea? areas) => new("A1", "Item", null, ProductType.Stock, unit, tax, null, null, false, false, false, true, true, [], [], null, areas);
        var mine = Make(ProductType.Stock);
        mine.SetAreas(BusinessArea.Carinderia, now);
        mine.ApplyRemote(Remote(null), 5, now);
        mine.Areas.ShouldBe(BusinessArea.Carinderia);
        mine.ApplyRemote(Remote(BusinessArea.Store | BusinessArea.FastFood), 6, now);
        mine.Areas.ShouldBe(BusinessArea.Store | BusinessArea.FastFood);
    }

    [Fact]
    public void A_business_lists_its_own_products_and_those_of_a_business_that_is_off()
    {
        var filter = new AreaFilter(BusinessArea.Carinderia, BusinessArea.Carinderia | BusinessArea.Store);
        filter.Includes(BusinessArea.Carinderia | BusinessArea.Store).ShouldBeTrue();
        filter.Includes(BusinessArea.Store).ShouldBeFalse();
        filter.Includes(BusinessArea.Gadgets).ShouldBeTrue();
    }
}

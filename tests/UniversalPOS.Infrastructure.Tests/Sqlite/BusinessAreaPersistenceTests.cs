using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Food;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Application.Reports;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Food;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Licensing;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>Sprint 15 on the real database: each business lists, receives, counts and reports its own items from the shared records.</summary>
public sealed class BusinessAreaPersistenceTests : IAsyncLifetime
{
    private LocalDatabase _db = null!;
    private Guid _piece;
    private Guid _order;
    private Guid _vat;

    public async Task InitializeAsync()
    {
        _db = await LocalDatabase.CreateAsync();
        await _db.CreateBusinessAsync();
        await InScopeAsync(sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin));
        await DoAsync(sp => TestShift.EnsureOpenAsync(sp));
        _piece = await _db.WithDbAsync(db => db.Units.Where(u => u.Code == "PC").Select(u => u.Id).SingleAsync());
        _order = await _db.WithDbAsync(db => db.Units.Where(u => u.Code == "ORDER").Select(u => u.Id).SingleAsync());
        _vat = await _db.WithDbAsync(db => db.TaxCategories.Where(t => t.Code == DefaultTaxCategories.Vat).Select(t => t.Id).SingleAsync());
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        LocalDatabase.DeleteDirectory(_db.Directory);
    }

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = _db.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private Task DoAsync(Func<IServiceProvider, Task> action) => InScopeAsync(async sp =>
    {
        await action(sp);
        return 0;
    });

    private Task SellsAsync(bool store = true, bool food = true, bool fast = false, bool gadgets = false) => DoAsync(sp =>
        sp.GetRequiredService<StoreModulesHandler>().SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(store, food, fast, false, gadgets))));

    private Task<Guid> ProductAsync(string sku, ProductType type = ProductType.Stock, BusinessArea? areas = null, decimal? price = null) => InScopeAsync(sp =>
        sp.GetRequiredService<ProductManagementHandler>().CreateAsync(new CreateProductCommand(sku, sku, null, type,
            type == ProductType.Menu ? _order : _piece, _vat, null, null, false, null, price, Areas: areas)));

    private async Task<string[]> ListAsync(BusinessArea? area, ProductKind kind = ProductKind.Any) =>
        (await InScopeAsync(sp => sp.GetRequiredService<ProductLookup>().SearchAsync(null, area: area, kind: kind))).Select(p => p.Sku).Order().ToArray();

    [Fact]
    public async Task Serial_numbers_and_warranty_are_asked_for_gadgets_or_where_an_item_has_them()
    {
        await SellsAsync(gadgets: true);
        var coffee = await ProductAsync("COFFEE", areas: BusinessArea.Store);
        var laptop = await ProductAsync("LAPTOP", areas: BusinessArea.Gadgets);
        var fan = await ProductAsync("FAN", areas: BusinessArea.Store);
        await DoAsync(sp => sp.GetRequiredService<ProductManagementHandler>().SetGadgetAsync(
            new SetProductGadgetCommand(fan, UniversalPOS.Domain.Gadgets.SerialTracking.None, null, null, 6, UniversalPOS.Domain.Gadgets.WarrantyBy.Store)));

        async Task<bool> AsksAsync(Guid id) => (await InScopeAsync(sp => sp.GetRequiredService<ProductLookup>().GetDetailsAsync(id)))!.AsksGadgetDetails;
        (await AsksAsync(coffee)).ShouldBeFalse();
        (await AsksAsync(laptop)).ShouldBeTrue();
        (await AsksAsync(fan)).ShouldBeTrue();
    }

    [Fact]
    public async Task What_other_branches_sell_is_not_listed_or_scanned_here_but_stock_that_is_left_stays_in_view()
    {
        await SellsAsync();
        var drinks = await CategoryAsync("Drinks");
        var here = await ItemAsync("HERE", null, BusinessArea.Store);
        var other = await ItemAsync("OTHER", drinks, BusinessArea.Store);
        var left = await ItemAsync("LEFT", null, BusinessArea.Store);
        var dish = await ItemAsync("DISH", null, BusinessArea.Carinderia, ProductType.Menu);
        await ReceiveAsync(left, 3, 10);
        var branch = await _db.WithDbAsync(db => db.Branches.Select(b => b.Id).SingleAsync());
        await _db.WithDbAsync(async db =>
        {
            foreach (var p in await db.Products.ToListAsync())
            {
                p.TakeSoldAt(p.Id == here ? [Guid.CreateVersion7(), branch] : [Guid.CreateVersion7()]);
                if (p.Id == other)
                {
                    p.AddBarcode("4800016641503", _piece, DateTimeOffset.UtcNow);
                }
            }

            return await db.SaveChangesAsync();
        });

        (await ListAsync(null)).ShouldBe(["HERE"]);
        (await StockAsync(null)).ShouldBe(["HERE", "LEFT"]);
        (await InScopeAsync(sp => sp.GetRequiredService<TillService>().ListTilesAsync(null, null))).Select(t => t.ProductId).ShouldBe([here]);
        (await InScopeAsync(sp => sp.GetRequiredService<FoodHandler>().ListMenuAsync())).ShouldBeEmpty();
        (await InScopeAsync(sp => sp.GetRequiredService<ItemCategories>().ListAsync())).ShouldBeEmpty();
        (await InScopeAsync(sp => sp.GetRequiredService<InventoryQueries>().ListOpeningCandidatesAsync())).Select(c => c.Sku).ShouldBe(["HERE"]);
        foreach (var code in new[] { "4800016641503", "OTHER" })
        {
            (await Should.ThrowAsync<Application.Common.ValidationException>(() => InScopeAsync(sp => sp.GetRequiredService<TillService>().ScanAsync(code))))
                .Message.ShouldContain("OTHER is not sold at this branch");
        }

        // Goods that arrive or are counted are still found; the record itself is here for old sales.
        (await InScopeAsync(sp => sp.GetRequiredService<ProductLookup>().FindByBarcodeAsync("4800016641503", anywhere: true)))!.ProductId.ShouldBe(other);
        (await InScopeAsync(sp => sp.GetRequiredService<ProductLookup>().GetDetailsAsync(dish))).Name.ShouldBe("DISH");
    }

    private async Task<string[]> StockAsync(BusinessArea? area) =>
        (await InScopeAsync(sp => sp.GetRequiredService<InventoryQueries>().ListStockAsync(null, area: area))).Rows.Select(r => r.Sku).Order().ToArray();

    private Task ReceiveAsync(Guid product, decimal quantity, decimal cost) => DoAsync(sp => sp.GetRequiredService<InventoryHandler>()
        .SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, "Supplier", null, null, null,
            [new StockLineInput(product, _piece, quantity, cost)], Post: true)));

    private Task SellAsync(Guid product, Guid unit, OrderType order = OrderType.None) => DoAsync(sp => sp.GetRequiredService<CheckoutHandler>()
        .CompleteAsync(new CompleteSaleCommand(new CartInput(PriceMode.Auto, [new CartLineInput(product, unit, 1)], OrderType: order), [new TenderInput("CASH", 500)])));

    private async Task<string[]> ReportAsync(ReportKind kind, BusinessArea? area, int column = 0)
    {
        var table = await InScopeAsync(async sp =>
        {
            var reports = sp.GetRequiredService<ReportsHandler>();
            var (from, to) = await reports.ResolveAsync(ReportPeriod.Today);
            return await reports.RunAsync(kind, from, to, area: area);
        });
        return table.Rows.Select(r => r[column]).Order().ToArray();
    }

    private Task<Guid> CategoryAsync(string name, Guid? parent = null) => InScopeAsync(sp =>
        sp.GetRequiredService<CatalogSetupHandler>().SaveCategoryAsync(new SaveCategoryCommand(null, name, parent)));

    private Task<Guid> ItemAsync(string sku, Guid? category, BusinessArea area, ProductType type = ProductType.Stock) => InScopeAsync(sp =>
        sp.GetRequiredService<ProductManagementHandler>().CreateAsync(new CreateProductCommand(sku, sku, null, type,
            type == ProductType.Menu ? _order : _piece, _vat, category, null, false, null, 10, Areas: area)));

    [Fact]
    public async Task The_category_filter_offers_only_what_the_service_uses_and_finds_subcategories()
    {
        await SellsAsync(gadgets: true);
        var noodles = await CategoryAsync("Test noodles");
        var instant = await CategoryAsync("Test instant", noodles);
        var phones = await CategoryAsync("Test phones");
        await CategoryAsync("Test unused");
        await ItemAsync("CANTON", instant, BusinessArea.Store);
        await ItemAsync("LOOSE", null, BusinessArea.Store);
        await ItemAsync("CHARGER", phones, BusinessArea.Gadgets);
        await ItemAsync("ULAM", phones, BusinessArea.Carinderia, ProductType.Menu);

        async Task<string[]> OfferedAsync(BusinessArea? area, bool stockOnly = false) =>
            [.. (await InScopeAsync(sp => sp.GetRequiredService<ItemCategories>().ListAsync(area, stockOnly: stockOnly))).Select(c => c.Name)];
        (await OfferedAsync(BusinessArea.Store)).ShouldBe(["Test noodles", "No category"]);
        (await OfferedAsync(BusinessArea.Gadgets)).ShouldBe(["Test phones"]);
        (await OfferedAsync(BusinessArea.Carinderia)).ShouldBe(["Test phones"]);
        (await OfferedAsync(BusinessArea.Carinderia, stockOnly: true)).ShouldBeEmpty();

        async Task<string[]> FoundAsync(Guid category) =>
            [.. (await InScopeAsync(sp => sp.GetRequiredService<ProductLookup>().SearchAsync(null, category, area: BusinessArea.Store))).Select(p => p.Sku)];
        (await FoundAsync(noodles)).ShouldBe(["CANTON"]);
        (await FoundAsync(CategoryTree.NoCategory)).ShouldBe(["LOOSE"]);
        (await InScopeAsync(sp => sp.GetRequiredService<ItemCategories>().ItemsOfAsync(noodles))).Count.ShouldBe(1);

        var tiles = await InScopeAsync(sp => sp.GetRequiredService<TillService>().ListTilesAsync(null, null, only: BusinessArea.Gadgets));
        tiles.Select(t => t.Name).ShouldBe(["CHARGER"]);
        (await InScopeAsync(sp => sp.GetRequiredService<TillService>().ListCategoriesAsync(area: BusinessArea.Gadgets))).Select(c => c.Name).ShouldBe(["Test phones"]);
    }

    [Fact]
    public async Task Stock_can_be_narrowed_to_more_than_one_category()
    {
        await SellsAsync();
        var noodles = await CategoryAsync("Test noodles");
        var instant = await CategoryAsync("Test instant", noodles);
        var drinks = await CategoryAsync("Test drinks");
        var soaps = await CategoryAsync("Test soaps");
        await ItemAsync("CANTON", instant, BusinessArea.Store);
        await ItemAsync("COLA", drinks, BusinessArea.Store);
        await ItemAsync("SOAP", soaps, BusinessArea.Store);
        await ItemAsync("LOOSE", null, BusinessArea.Store);

        async Task<string[]> FoundAsync(params Guid[] categories) =>
            [.. (await InScopeAsync(sp => sp.GetRequiredService<InventoryQueries>().ListStockAsync(null, categories))).Rows.Select(r => r.Sku).Order()];
        (await FoundAsync(noodles, drinks)).ShouldBe(["CANTON", "COLA"]);
        (await FoundAsync(soaps, CategoryTree.NoCategory)).ShouldBe(["LOOSE", "SOAP"]);
        (await FoundAsync()).ShouldBe(["CANTON", "COLA", "LOOSE", "SOAP"]);
    }

    [Fact]
    public async Task Stock_puts_out_and_low_items_first()
    {
        await SellsAsync();
        var full = await ProductAsync("AFULL");
        await ReceiveAsync(full, 50, 10);
        var low = await ProductAsync("BLOW");
        await ReceiveAsync(low, 2, 10);
        await DoAsync(sp => sp.GetRequiredService<InventoryHandler>().SetReorderLevelAsync(new SetReorderLevelCommand(low, 5)));
        await ProductAsync("COUT");

        var rows = (await InScopeAsync(sp => sp.GetRequiredService<InventoryQueries>().ListStockAsync(null, lowFirst: true))).Rows;
        rows.Last().Sku.ShouldBe("AFULL");
        rows.Select(r => r.Sku).ShouldBe(["COUT", "BLOW", "AFULL"]);
    }

    [Fact]
    public async Task Each_business_lists_receives_and_counts_its_own_items()
    {
        await SellsAsync();
        var soap = await ProductAsync("SOAP", price: 20);
        var pork = await ProductAsync("PORK", areas: BusinessArea.Carinderia);
        await ProductAsync("COLA", areas: BusinessArea.Store | BusinessArea.Carinderia, price: 25);
        await ProductAsync("ADOBO", ProductType.Menu, price: 80);

        (await ListAsync(null)).ShouldBe(["ADOBO", "COLA", "PORK", "SOAP"], ignoreOrder: true);
        (await ListAsync(BusinessArea.Store)).ShouldBe(["COLA", "SOAP"]);
        (await ListAsync(BusinessArea.Carinderia, ProductKind.Goods)).ShouldBe(["COLA", "PORK"]);
        (await ListAsync(BusinessArea.Carinderia, ProductKind.MenuItems)).ShouldBe(["ADOBO"]);
        (await StockAsync(BusinessArea.Store)).ShouldBe(["COLA", "SOAP"]);
        (await StockAsync(BusinessArea.Carinderia)).ShouldBe(["COLA", "PORK"]);

        await ReceiveAsync(soap, 5, 12);
        await ReceiveAsync(pork, 3, 250);
        async Task<int> DocumentsAsync(BusinessArea? area) =>
            (await InScopeAsync(sp => sp.GetRequiredService<InventoryQueries>().ListDocumentsAsync(area: area))).Count;
        (await DocumentsAsync(null), await DocumentsAsync(BusinessArea.Store), await DocumentsAsync(BusinessArea.Carinderia)).ShouldBe((2, 1, 1));

        var count = await InScopeAsync(sp => sp.GetRequiredService<InventoryHandler>().StartCountAsync(new StartCountCommand(null, false, Area: BusinessArea.Carinderia)));
        (await InScopeAsync(sp => sp.GetRequiredService<InventoryQueries>().GetDocumentAsync(count))).Lines.Select(l => l.Sku).Order().ShouldBe(["COLA", "PORK"]);

        // Bringing in an item the store already has keeps it in the store too.
        (await InScopeAsync(sp => sp.GetRequiredService<ProductManagementHandler>().AddToAreaAsync(new AddToAreaCommand([soap, pork], BusinessArea.Carinderia)))).ShouldBe(1);
        (await StockAsync(BusinessArea.Carinderia)).ShouldBe(["COLA", "PORK", "SOAP"]);
        (await StockAsync(BusinessArea.Store)).ShouldBe(["COLA", "SOAP"]);

        // The product screen saves the details and the businesses together; a service with stock keeps the item until it is transferred.
        Task SaveAsync() => DoAsync(sp => sp.GetRequiredService<ProductManagementHandler>().UpdateAsync(
            new UpdateProductCommand(soap, "Soap bar", null, ProductType.Stock, _vat, null, null, false, Areas: BusinessArea.Carinderia)));
        (await Should.ThrowAsync<UniversalPOS.Application.Common.ValidationException>(SaveAsync)).Message.ShouldStartWith("Store still has 5 of Soap bar.");
        await DoAsync(sp => sp.GetRequiredService<InventoryHandler>().SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.ServiceTransfer, null, null, null, null,
            [new StockLineInput(soap, _piece, 5)], Post: true, Area: BusinessArea.Store, ToArea: BusinessArea.Carinderia)));
        await SaveAsync();
        (await StockAsync(BusinessArea.Store)).ShouldBe(["COLA"]);
        (await StockAsync(BusinessArea.Carinderia)).ShouldBe(["COLA", "PORK", "SOAP"]);
    }

    [Fact]
    public async Task Nothing_disappears_when_a_business_is_switched_off_or_only_one_is_on()
    {
        await SellsAsync();
        await ProductAsync("SOAP");
        await ProductAsync("PORK", areas: BusinessArea.Carinderia);
        await SellsAsync(store: false);
        (await StockAsync(BusinessArea.Carinderia)).ShouldBe(["PORK", "SOAP"]);
        await SellsAsync(food: false);
        (await StockAsync(BusinessArea.Store)).ShouldBe(["PORK", "SOAP"]);
    }

    [Fact]
    public async Task Tills_show_their_own_items_and_supplies_without_a_price_stay_off_the_carinderia_till()
    {
        await SellsAsync();
        await ProductAsync("SOAP", price: 20);
        await ProductAsync("PORK", areas: BusinessArea.Carinderia);
        await ProductAsync("COLA", areas: BusinessArea.Store | BusinessArea.Carinderia, price: 25);
        await ProductAsync("ADOBO", ProductType.Menu, price: 80);
        await ProductAsync("LATTE", ProductType.Menu, BusinessArea.FastFood, 120);
        await SellsAsync(fast: true);
        async Task<string[]> TilesAsync(bool menu) => (await InScopeAsync(sp => sp.GetRequiredService<TillService>()
            .ListTilesAsync(null, null, menuOnly: menu, exceptMenu: !menu))).Select(t => t.Sku).Order().ToArray();
        (await TilesAsync(menu: false)).ShouldBe(["COLA", "SOAP"]);
        (await TilesAsync(menu: true)).ShouldBe(["ADOBO", "COLA"]);
    }

    [Fact]
    public async Task Reports_count_a_shared_item_where_it_was_sold()
    {
        await SellsAsync();
        var soap = await ProductAsync("SOAP", price: 20);
        var cola = await ProductAsync("COLA", areas: BusinessArea.Store | BusinessArea.Carinderia, price: 25);
        var adobo = await ProductAsync("ADOBO", ProductType.Menu, price: 80);
        await ReceiveAsync(cola, 10, 15);
        await ReceiveAsync(soap, 10, 15);
        await SellAsync(soap, _piece);
        await SellAsync(cola, _piece, OrderType.DineIn);
        await SellAsync(adobo, _order, OrderType.DineIn);

        (await ReportAsync(ReportKind.SalesByProduct, null)).ShouldBe(["ADOBO (ADOBO)", "COLA (COLA)", "SOAP (SOAP)"]);
        (await ReportAsync(ReportKind.SalesByProduct, BusinessArea.Store)).ShouldBe(["SOAP (SOAP)"]);
        (await ReportAsync(ReportKind.ProfitByProduct, BusinessArea.Carinderia)).ShouldBe(["ADOBO (ADOBO)", "COLA (COLA)"]);
        (await ReportAsync(ReportKind.SalesByCategory, BusinessArea.Carinderia)).Length.ShouldBe(1);
        (await ReportAsync(ReportKind.FoodByOrderType, BusinessArea.Carinderia)).ShouldBe(["Dine-in"]);
        (await ReportAsync(ReportKind.PurchasesByProduct, BusinessArea.Carinderia)).Length.ShouldBe(1);
        (await ReportAsync(ReportKind.StockOnHand, BusinessArea.Store)).Length.ShouldBe(2);
        await SellsAsync(fast: true);
        (await ReportAsync(ReportKind.SalesByProduct, BusinessArea.FastFood)).ShouldBeEmpty();
        (await ReportAsync(ReportKind.FoodByOrderType, BusinessArea.FastFood)).ShouldBeEmpty();
        await Should.ThrowAsync<Application.Common.ValidationException>(() => ReportAsync(ReportKind.CashShifts, BusinessArea.Store));

        // Store and gadgets share the Sell till, so there the item decides.
        var phone = await ProductAsync("PHONE", areas: BusinessArea.Gadgets, price: 400);
        await SellsAsync(gadgets: true);
        await SellAsync(phone, _piece);
        (await ReportAsync(ReportKind.SalesByProduct, BusinessArea.Gadgets)).ShouldBe(["PHONE (PHONE)"]);
        (await ReportAsync(ReportKind.SalesByProduct, BusinessArea.Store)).ShouldBe(["SOAP (SOAP)"]);
    }

    [Fact]
    public async Task Every_report_offered_for_a_business_runs()
    {
        await SellsAsync(fast: true, gadgets: true);
        foreach (var area in BusinessAreas.Each(BusinessArea.All))
        {
            foreach (var option in ReportsHandler.OptionsFor(area))
            {
                await Should.NotThrowAsync(() => ReportAsync(option.Kind, area), $"{area} {option.Kind}");
            }
        }
    }

    [Fact]
    public async Task An_update_puts_existing_products_in_their_business()
    {
        await SellsAsync(fast: true);
        await ProductAsync("SOAP");
        await ProductAsync("ADOBO", ProductType.Menu);
        var coffee = await ProductAsync("COFFEE", ProductType.Menu);
        var beans = await ProductAsync("BEANS");
        await DoAsync(sp => sp.GetRequiredService<RecipeHandler>().SaveAsync(new SaveRecipeCommand(coffee, _order, [new(beans, _piece, 1)])));
        await _db.WithDbAsync(async db =>
        {
            await db.GetService<IMigrator>().MigrateAsync("20261222233414_S14_Gadgets");
            await db.Database.MigrateAsync();
            return 0;
        });
        var areas = await _db.WithDbAsync(db => db.Products.AsNoTracking().Where(p => p.TenantId != Guid.Empty).ToDictionaryAsync(p => p.Sku, p => p.Areas));
        areas["SOAP"].ShouldBe(BusinessArea.Store);
        areas["ADOBO"].ShouldBe(BusinessArea.Carinderia | BusinessArea.FastFood);
        areas["BEANS"].ShouldBe(BusinessArea.Store | BusinessArea.Carinderia | BusinessArea.FastFood);
    }

    [Fact]
    public async Task The_product_file_carries_the_businesses()
    {
        await SellsAsync();
        await ProductAsync("PORK", areas: BusinessArea.Carinderia);
        await ProductAsync("COLA", areas: BusinessArea.Store | BusinessArea.Carinderia);
        var csv = await InScopeAsync(sp => sp.GetRequiredService<CatalogCsvHandler>().ExportAsync());
        csv.ShouldContain("store|carinderia");
        (await InScopeAsync(sp => sp.GetRequiredService<CatalogCsvHandler>().PreviewAsync(csv))).UpdatedProducts.ShouldBe(0);
        Task<CatalogImportSummary> ImportAsync(string text) => InScopeAsync(sp => sp.GetRequiredService<CatalogCsvHandler>().ImportAsync(text));
        (await ImportAsync("sku,name,unit,used_in\nPORK,,PC,fastfood\nCOLA,Cola,PC,\n")).UpdatedProducts.ShouldBe(2);
        (await ImportAsync("sku,name,unit,used_in\nPORK,,PC,kitchen\n")).Errors.ShouldHaveSingleItem().Message.ShouldContain("used_in");
        var areas = await _db.WithDbAsync(db => db.Products.AsNoTracking().ToDictionaryAsync(p => p.Sku, p => p.Areas));
        (areas["PORK"], areas["COLA"]).ShouldBe((BusinessArea.FastFood, BusinessArea.Store | BusinessArea.Carinderia));
    }
}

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

/// <summary>Sprint 39 on the real database: every service has its own stock and may have its own price.</summary>
public sealed class ServiceStockPersistenceTests : IAsyncLifetime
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

    private Task SaveAsync(StockDocumentType type, BusinessArea? area, BusinessArea? to, params StockLineInput[] lines) => DoAsync(sp => sp.GetRequiredService<InventoryHandler>()
        .SaveAsync(new EditStockDocumentCommand(null, type, null, null, null, null, lines, Post: true, Area: area, ToArea: to)));

    private Task ReceiveAsync(Guid product, decimal quantity, decimal cost, BusinessArea? area) =>
        SaveAsync(StockDocumentType.Delivery, area, null, new StockLineInput(product, _piece, quantity, cost));

    private Task<Dictionary<BusinessArea, (decimal OnHand, decimal Cost)>> StockAsync(Guid product) => _db.WithDbAsync(async db =>
        (await db.StockBalances.AsNoTracking().Where(b => b.ProductId == product).ToListAsync()).ToDictionary(b => b.Area, b => (b.OnHand.Value, b.AverageCost.Amount)));

    private Task SellAsync(Guid product, Guid unit, OrderType order = OrderType.None) => DoAsync(sp => sp.GetRequiredService<CheckoutHandler>()
        .CompleteAsync(new CompleteSaleCommand(new CartInput(PriceMode.Auto, [new CartLineInput(product, unit, 1)], OrderType: order), [new TenderInput("CASH", 500)])));

    private Task SetPriceAsync(Guid product, decimal? amount, BusinessArea? service, bool branch = false) => DoAsync(sp => sp.GetRequiredService<PriceManagementHandler>()
        .SetPriceAsync(new SetPriceCommand(product, _piece, amount, StoreList: branch, Service: service)));

    private async Task<decimal?> PriceAsync(Guid product, BusinessArea? service) =>
        (await InScopeAsync(sp => sp.GetRequiredService<ProductLookup>().SearchAsync(null, area: service))).Single(p => p.Id == product).Price;

    [Fact]
    public async Task The_carinderia_sells_from_its_own_stock_and_gets_goods_from_the_store_by_a_transfer()
    {
        await SellsAsync();
        var coke = await ProductAsync("COKE", areas: BusinessArea.Store | BusinessArea.Carinderia, price: 25);
        await ReceiveAsync(coke, 10, 20, BusinessArea.Store);
        (await StockAsync(coke)).ShouldBe(new Dictionary<BusinessArea, (decimal, decimal)> { [BusinessArea.Store] = (10, 20) }, ignoreOrder: true);

        await SaveAsync(StockDocumentType.ServiceTransfer, BusinessArea.Store, BusinessArea.Carinderia, new StockLineInput(coke, _piece, 4));
        (await StockAsync(coke)).ShouldBe(new Dictionary<BusinessArea, (decimal, decimal)> { [BusinessArea.Store] = (6, 20), [BusinessArea.Carinderia] = (4, 20) }, ignoreOrder: true);

        await SellAsync(coke, _piece, OrderType.DineIn);
        await SellAsync(coke, _piece);
        await SellAsync(coke, _piece);
        (await StockAsync(coke)).ShouldBe(new Dictionary<BusinessArea, (decimal, decimal)> { [BusinessArea.Store] = (4, 20), [BusinessArea.Carinderia] = (3, 20) }, ignoreOrder: true);

        var row = (await InScopeAsync(sp => sp.GetRequiredService<InventoryQueries>().ListStockAsync(null, area: BusinessArea.Carinderia))).Rows.Single(r => r.ProductId == coke);
        row.OnHand.ShouldBe(3);
        row.OtherServices.ShouldNotBeNull().ShouldContain("Store 4");

        // More than the store has can't go, and nothing changes.
        await Should.ThrowAsync<UniversalPOS.Application.Common.ValidationException>(() =>
            SaveAsync(StockDocumentType.ServiceTransfer, BusinessArea.Store, BusinessArea.Carinderia, new StockLineInput(coke, _piece, 5)));
        (await StockAsync(coke))[BusinessArea.Store].ShouldBe((4, 20));
        (await _db.WithDbAsync(db => db.StockMovements.CountAsync(m => m.Type == StockMovementType.TransferOut || m.Type == StockMovementType.TransferIn))).ShouldBe(2);
    }

    [Fact]
    public async Task A_delivery_in_a_service_ticks_the_item_there_and_keeps_its_own_cost()
    {
        await SellsAsync();
        var egg = await ProductAsync("EGG", price: 9);
        await ReceiveAsync(egg, 30, 7, null);
        await ReceiveAsync(egg, 12, 8, BusinessArea.Carinderia);

        (await StockAsync(egg)).ShouldBe(new Dictionary<BusinessArea, (decimal, decimal)> { [BusinessArea.Store] = (30, 7), [BusinessArea.Carinderia] = (12, 8) }, ignoreOrder: true);
        (await _db.WithDbAsync(db => db.Products.Where(p => p.Id == egg).Select(p => p.Areas).SingleAsync())).ShouldBe(BusinessArea.Store | BusinessArea.Carinderia);
    }

    [Fact]
    public async Task A_price_set_in_a_service_is_that_services_and_the_others_keep_theirs()
    {
        await SellsAsync();
        var coke = await ProductAsync("COKE", areas: BusinessArea.Store | BusinessArea.Carinderia, price: 25);
        (await PriceAsync(coke, BusinessArea.Carinderia)).ShouldBe(25);

        await SetPriceAsync(coke, 35, BusinessArea.Carinderia);
        (await PriceAsync(coke, BusinessArea.Store), await PriceAsync(coke, BusinessArea.Carinderia)).ShouldBe((25, 35));
        await SetPriceAsync(coke, 27, BusinessArea.Store);
        (await PriceAsync(coke, BusinessArea.Store), await PriceAsync(coke, BusinessArea.Carinderia)).ShouldBe((27, 35));

        await SellAsync(coke, _piece);
        await SellAsync(coke, _piece, OrderType.DineIn);
        (await _db.WithDbAsync(db => db.Sales.OrderBy(s => s.Id).ToListAsync())).Select(s => s.Total.Amount).ShouldBe([27m, 35m]);

        // An item of one service has one price, as before.
        var soap = await ProductAsync("SOAP", areas: BusinessArea.Store, price: 10);
        await SetPriceAsync(soap, 12, BusinessArea.Store);
        (await _db.WithDbAsync(db => db.PriceLists.CountAsync())).ShouldBe(3); // the first prices, the carinderia's, the store's
        (await PriceAsync(soap, null)).ShouldBe(12);
    }

    [Fact]
    public async Task Updating_puts_the_stock_in_the_service_that_uses_the_item_and_loses_nothing()
    {
        await SellsAsync(store: false, food: true, gadgets: true);
        var coke = await ProductAsync("COKE", areas: BusinessArea.Store | BusinessArea.Carinderia, price: 25);
        var phone = await ProductAsync("PHONE", areas: BusinessArea.Gadgets, price: 5000);
        var soap = await ProductAsync("SOAP", areas: BusinessArea.Store, price: 10);
        await ReceiveAsync(coke, 10, 20, null);
        await ReceiveAsync(phone, 2, 4000, null);
        await ReceiveAsync(soap, 5, 8, null);

        await _db.WithDbAsync(async db =>
        {
            var before = db.Database.GetMigrations().TakeWhile(m => !m.EndsWith("_S39_ServiceStock", StringComparison.Ordinal)).Last();
            await db.GetService<IMigrator>().MigrateAsync(before);
            await db.Database.MigrateAsync();
            return 0;
        });

        (await StockAsync(coke)).ShouldBe(new Dictionary<BusinessArea, (decimal, decimal)> { [BusinessArea.Carinderia] = (10, 20) }, ignoreOrder: true); // the store is off here
        (await StockAsync(phone)).ShouldBe(new Dictionary<BusinessArea, (decimal, decimal)> { [BusinessArea.Gadgets] = (2, 4000) }, ignoreOrder: true);
        (await StockAsync(soap)).ShouldBe(new Dictionary<BusinessArea, (decimal, decimal)> { [BusinessArea.Store] = (5, 8) }, ignoreOrder: true); // used by no service that is on: it keeps its own
        (await _db.WithDbAsync(db => db.StockMovements.Select(m => new { m.ProductId, m.Area }).ToListAsync())).ToDictionary(m => m.ProductId, m => m.Area)
            .ShouldBe(new Dictionary<Guid, BusinessArea> { [coke] = BusinessArea.Carinderia, [phone] = BusinessArea.Gadgets, [soap] = BusinessArea.Store }, ignoreOrder: true);
        await SellAsync(coke, _piece, OrderType.DineIn);
        (await StockAsync(coke))[BusinessArea.Carinderia].ShouldBe((9, 20));
    }

    [Fact]
    public async Task The_sales_list_of_a_service_shows_its_own_part_and_all_sales_adds_them_up()
    {
        await SellsAsync(gadgets: true);
        var soap = await ProductAsync("SOAP", areas: BusinessArea.Store, price: 10);
        var mouse = await ProductAsync("MOUSE", areas: BusinessArea.Gadgets, price: 200);
        var rice = await ProductAsync("RICE", ProductType.Menu, BusinessArea.Carinderia, 15);
        await SellAsync(soap, _piece);
        await SellAsync(rice, _order, OrderType.DineIn);
        await DoAsync(sp => sp.GetRequiredService<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(
            new CartInput(PriceMode.Auto, [new CartLineInput(soap, _piece, 2), new CartLineInput(mouse, _piece, 1)]), [new TenderInput("CASH", 500)])));

        Task<SalesDay> DayAsync(BusinessArea? service) => InScopeAsync(sp => sp.GetRequiredService<SalesQueries>().ListDayAsync(null, service: service));
        var all = await DayAsync(null);
        (all.Count, all.Total).ShouldBe((3, 245));
        all.ByService.Select(s => (s.Service, s.Count, s.Amount)).ShouldBe(
            [(BusinessArea.Store, 2, 30m), (BusinessArea.Carinderia, 1, 15m), (BusinessArea.Gadgets, 1, 200m)]);
        all.Rows.Single(r => r.Total == 220).Services.ShouldBe(BusinessArea.Store | BusinessArea.Gadgets);

        var store = await DayAsync(BusinessArea.Store);
        (store.Count, store.Total).ShouldBe((2, 30));
        store.ByMethod.ShouldBeEmpty(); // one cash payment paid for both services
        var carinderia = await DayAsync(BusinessArea.Carinderia);
        carinderia.Rows.Single().OrderText.ShouldBe("Dine-in");
        carinderia.ByMethod.Single().Amount.ShouldBe(15);
        (await DayAsync(BusinessArea.Gadgets)).Total.ShouldBe(200);
    }

    [Fact]
    public async Task A_service_lists_its_own_categories_and_a_name_in_two_services_is_one_category()
    {
        await SellsAsync();
        Task<Guid> AddAsync(string name, BusinessArea area) => InScopeAsync(sp => sp.GetRequiredService<CatalogSetupHandler>()
            .SaveCategoryAsync(new SaveCategoryCommand(null, name, null, null, area)));
        Task<IReadOnlyList<ServiceCategory>> OfAsync(BusinessArea area) => InScopeAsync(sp => sp.GetRequiredService<ItemCategories>().OfServiceAsync(area));

        await AddAsync("Zz soaps", BusinessArea.Store);
        var drinks = await AddAsync("Zz drinks", BusinessArea.Store);
        (await OfAsync(BusinessArea.Carinderia)).ShouldNotContain(c => c.Name.StartsWith("Zz", StringComparison.Ordinal));

        (await AddAsync("zz drinks", BusinessArea.Carinderia)).ShouldBe(drinks);
        var seen = (await OfAsync(BusinessArea.Carinderia)).Single(c => c.Name.StartsWith("Zz", StringComparison.Ordinal));
        (seen.Id, seen.Others, seen.Items).ShouldBe((drinks, BusinessArea.Store, 0));
        (await OfAsync(BusinessArea.Store)).Count(c => c.Name.StartsWith("Zz", StringComparison.Ordinal)).ShouldBe(2);
    }

    [Fact]
    public async Task The_forms_of_a_service_offer_only_its_own_categories_brands_and_items()
    {
        await SellsAsync();
        await InScopeAsync(sp => sp.GetRequiredService<CatalogSetupHandler>().SaveBrandAsync(new SaveBrandCommand(null, "Zz Works")));
        var kopiko = await InScopeAsync(async sp => (await sp.GetRequiredService<CatalogSetupHandler>().ListBrandsAsync()).Single(b => b.Name == "Kopiko").Id);
        async Task<List<string>> BrandsAsync(BusinessArea area) => await InScopeAsync(async sp =>
        {
            var offered = await sp.GetRequiredService<ItemCategories>().BrandsOfAsync(area);
            return (await sp.GetRequiredService<CatalogSetupHandler>().ListBrandsAsync()).Where(b => offered.Contains(b.Id)).Select(b => b.Name).ToList();
        });
        Task<IReadOnlyList<ServiceCategory>> AllAsync(BusinessArea area) => InScopeAsync(sp => sp.GetRequiredService<ItemCategories>().OfServiceAsync(area, all: true));

        // The usual names of a store stay in the Store; one the owner added belongs to nobody yet, so every service offers it.
        (await BrandsAsync(BusinessArea.Store)).ShouldSatisfyAllConditions(x => x.ShouldContain("Kopiko"), x => x.ShouldContain("Zz Works"));
        (await BrandsAsync(BusinessArea.Gadgets)).ShouldBe(["Zz Works"]);
        (await AllAsync(BusinessArea.Store)).ShouldContain(c => c.Name == "Canned goods");
        (await AllAsync(BusinessArea.Gadgets)).ShouldNotContain(c => c.Name == "Canned goods");

        // A gadget with a usual brand brings the brand along.
        var gadget = await ProductAsync("PHONE", areas: BusinessArea.Gadgets, price: 5000);
        await InScopeAsync(async sp =>
        {
            var d = await sp.GetRequiredService<ProductLookup>().GetDetailsAsync(gadget);
            await sp.GetRequiredService<ProductManagementHandler>().UpdateAsync(new UpdateProductCommand(d.Id, d.Name, d.ReceiptName, d.Type, d.TaxCategoryId, d.CategoryId, kopiko,
                d.AllowPriceOverride));
            return 0;
        });
        (await BrandsAsync(BusinessArea.Gadgets)).ShouldBe(["Kopiko", "Zz Works"], ignoreOrder: true);

        // A scanned item of another service says where it is; without a service every item is fine.
        var soap = await ProductAsync("SOAP", areas: BusinessArea.Store, price: 10);
        Task<string?> WhereAsync(BusinessArea? area) => InScopeAsync(sp => sp.GetRequiredService<ProductLookup>().NotHereAsync(soap, area));
        (await WhereAsync(BusinessArea.Store)).ShouldBeNull();
        (await WhereAsync(null)).ShouldBeNull();
        (await WhereAsync(BusinessArea.Carinderia)).ShouldNotBeNull().ShouldContain("is in Store, not in Carinderia.");
    }
}

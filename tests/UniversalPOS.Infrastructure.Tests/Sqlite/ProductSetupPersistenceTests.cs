using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>Sprint 08b on the real encrypted database: SKU suggestion, built-in lists on upgrade, discount records.</summary>
public sealed class ProductSetupPersistenceTests : IAsyncLifetime
{
    private LocalDatabase _db = null!;

    public async Task InitializeAsync() => _db = await LocalDatabase.CreateAsync();

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        LocalDatabase.DeleteDirectory(_db.Directory);
    }

    private async Task<T> Use<TService, T>(Func<TService, Task<T>> action) where TService : notnull
    {
        await using var scope = _db.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private Task SignInAsync() => Use<SignInHandler, int>(async h =>
    {
        await h.SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin);
        return 0;
    });

    private async Task<Guid> ItemAsync(string sku)
    {
        var pc = await _db.WithDbAsync(db => db.Units.Where(u => u.Code == "PC").Select(u => u.Id).SingleAsync());
        var vat = await _db.WithDbAsync(db => db.TaxCategories.Where(t => t.Code == DefaultTaxCategories.Vat).Select(t => t.Id).SingleAsync());
        return await Use<ProductManagementHandler, Guid>(h => h.CreateAsync(new CreateProductCommand(sku, "Item " + sku, null,
            ProductType.Stock, pc, vat, null, null, false, null, 100m)));
    }

    [Fact]
    public async Task Suggested_sku_reads_the_highest_numeric_sku_from_the_database()
    {
        await _db.CreateBusinessAsync();
        await SignInAsync();
        (await Use<ProductManagementHandler, string>(h => h.NextSkuAsync())).ShouldBe("000001");
        await ItemAsync("SOAP");
        await ItemAsync("000009");
        await ItemAsync("000123");
        await ItemAsync("12A");
        (await Use<ProductManagementHandler, string>(h => h.NextSkuAsync())).ShouldBe("000124");
    }

    [Fact]
    public async Task Discount_record_is_saved_encrypted_with_the_sale()
    {
        await _db.CreateBusinessAsync();
        await SignInAsync();
        var item = await ItemAsync("SOAP");
        var pc = await _db.WithDbAsync(db => db.Units.Where(u => u.Code == "PC").Select(u => u.Id).SingleAsync());
        await Use<InventoryHandler, EditStockDocumentResult>(h => h.SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, "S",
            null, null, null, [new StockLineInput(item, pc, 10, 50m)], Post: true)));
        await Use<ShiftHandler, ShiftView>(h => h.OpenAsync(new OpenShiftCommand(1000m)));
        var sale = await Use<CheckoutHandler, CompleteSaleResult>(c => c.CompleteAsync(new CompleteSaleCommand(
            new CartInput(PriceMode.Auto, [new CartLineInput(item, pc, 1, Discount: 10)]), [new TenderInput("CASH", 90m)],
            DiscountRecipient: new DiscountRecipientInput("Juan Cruz", "A-12345678"))));

        var row = await _db.WithDbAsync(db => db.Sales.AsNoTracking().SingleAsync(s => s.Id == sale.SaleId));
        row.DiscountRecipientName.ShouldBe("Juan Cruz");
        row.DiscountRecipientIdLast4.ShouldBe("5678");
        row.DiscountRecipientIdProtected.ShouldNotBeNull();
        row.DiscountRecipientIdProtected.ShouldNotContain("12345678");
        (await Use<SalesQueries, SaleDetails>(q => q.GetAsync(sale.SaleId))).DiscountRecipient.ShouldBe("Juan Cruz · ID ••••5678");
    }

    [Fact]
    public async Task Upgrading_a_sprint_08_database_adds_the_built_in_lists_once_and_keeps_the_users_own()
    {
        await _db.CreateBusinessAsync();
        await SignInAsync();
        await _db.ClearBuiltInListsAsync();
        await Use<CatalogSetupHandler, Guid>(h => h.SaveBrandAsync(new SaveBrandCommand(null, "lucky me!")));
        await _db.WithDbAsync(async db =>
        {
            await db.GetService<IMigrator>().MigrateAsync("20261213044800_S8_SuppliersExpenses");
            return 0;
        });
        var dir = _db.Directory;
        var keys = _db.Keys;
        await _db.DisposeAsync();
        SqliteConnection.ClearAllPools();

        _db = await LocalDatabase.CreateAsync(dir, keys);
        for (var run = 0; run < 2; run++)
        {
            await Use<StartupUpgradeHandler, int>(async u =>
            {
                await u.RunAsync();
                return 0;
            });
        }

        var brands = await _db.WithDbAsync(db => db.Brands.Select(b => b.Name).ToListAsync());
        brands.Count.ShouldBe(BuiltInCatalog.Brands.Count); // the user's "lucky me!" stands in for the built-in "Lucky Me!"
        brands.ShouldContain("lucky me!");
        brands.ShouldNotContain("Lucky Me!");
        (await _db.WithDbAsync(db => db.Categories.CountAsync())).ShouldBe(BuiltInCatalog.Categories.Sum(c => 1 + c.Children.Length));
        (await _db.WithDbAsync(db => db.Units.CountAsync())).ShouldBe(LocalDatabase.SeededUnitCount);
    }
}

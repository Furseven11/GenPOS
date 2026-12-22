using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

[Collection(SpeedCollection.Name)]
public sealed class CatalogPersistenceTests : IAsyncLifetime
{
    private LocalDatabase _db = null!;

    public async Task InitializeAsync() => _db = await LocalDatabase.CreateAsync();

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

    private async Task SignInOwnerAsync()
    {
        await InScopeAsync(async sp => await sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername,
            LocalDatabase.OwnerPin));
    }

    private Task<Guid> UnitAsync(string code) => _db.WithDbAsync(db => db.Units.Where(u => u.Code == code).Select(u => u.Id).SingleAsync());

    private Task<Guid> TaxAsync(string code) =>
        _db.WithDbAsync(db => db.TaxCategories.Where(t => t.Code == code).Select(t => t.Id).SingleAsync());

    [Fact]
    public async Task First_run_seeds_units_tax_rates_price_list_and_tax_settings()
    {
        await _db.CreateBusinessAsync();

        var (units, rates, lists, tax) = await _db.WithDbAsync(async db => (
            await db.Units.CountAsync(),
            await db.TaxRates.ToListAsync(),
            await db.PriceLists.ToListAsync(),
            await db.BusinessSettings.CountAsync(s => s.Key == "tax")));

        units.ShouldBe(LocalDatabase.SeededUnitCount);
        rates.Count.ShouldBe(3);
        rates.Max(r => r.Rate).ShouldBe(0.12m);
        lists.ShouldHaveSingleItem().IsDefault.ShouldBeTrue();
        tax.ShouldBe(1);
    }

    [Fact]
    public async Task Product_with_pack_sizes_barcodes_and_prices_round_trips()
    {
        await _db.CreateBusinessAsync();
        await SignInOwnerAsync();
        var pc = await UnitAsync("PC");
        var box = await UnitAsync("BOX");
        var vat = await TaxAsync("VAT");

        var id = await InScopeAsync(sp => sp.GetRequiredService<ProductManagementHandler>().CreateAsync(
            new CreateProductCommand("COLA-330", "Cola 330ml can", null, ProductType.Stock, pc, vat, null, null, false, "4800016644306", 25m)));
        await InScopeAsync(async sp =>
        {
            var products = sp.GetRequiredService<ProductManagementHandler>();
            await products.AddPackSizeAsync(new AddPackSizeCommand(id, box, 24m));
            await products.AddBarcodeAsync(new AddBarcodeCommand(id, "14800016644303", box));
            return 0;
        });
        await InScopeAsync(async sp =>
        {
            var prices = sp.GetRequiredService<PriceManagementHandler>();
            await prices.SetPriceAsync(new SetPriceCommand(id, box, 560m));
            await prices.SetPriceAsync(new SetPriceCommand(id, pc, 27m, StoreList: true));
            return 0;
        });

        var hit = await InScopeAsync(sp => sp.GetRequiredService<ProductLookup>().FindByBarcodeAsync("14800016644303"));
        hit.ShouldNotBeNull();
        hit.QuantityInBase.ShouldBe(24m);
        hit.Price.ShouldBe(560m);
        var piece = await InScopeAsync(sp => sp.GetRequiredService<ProductLookup>().FindByBarcodeAsync("4800016644306"));
        piece!.Price.ShouldBe(27m);
        piece.PriceSource.ShouldBe(PriceSource.StoreList);
        (await InScopeAsync(sp => sp.GetRequiredService<ProductLookup>().SearchAsync("cola can"))).ShouldHaveSingleItem();
        (await InScopeAsync(sp => sp.GetRequiredService<ProductLookup>().SearchAsync("cola-3"))).ShouldHaveSingleItem();

        var (product, priceRows, lists) = await _db.WithDbAsync(async db => (
            await db.Products.SingleAsync(),
            await db.ProductPrices.CountAsync(),
            await db.PriceLists.CountAsync()));
        product.Units.Count.ShouldBe(2);
        product.Barcodes.Count.ShouldBe(2);
        product.RowVersion.ShouldBeGreaterThan(1);
        priceRows.ShouldBe(3);
        lists.ShouldBe(2);
    }

    [Fact]
    public async Task Database_refuses_a_barcode_on_two_products()
    {
        await _db.CreateBusinessAsync();
        var tenant = await _db.WithDbAsync(db => db.Tenants.Select(t => t.Id).SingleAsync());
        var pc = await UnitAsync("PC");
        var vat = await TaxAsync("VAT");
        var now = DateTimeOffset.UtcNow;

        await _db.WithDbAsync(async db =>
        {
            var a = new Product(Guid.CreateVersion7(), tenant, "A", "A", null, ProductType.Stock, pc, vat, null, null, false, now);
            a.AddBarcode("4800016644306", pc, now);
            db.Products.Add(a);
            return await db.SaveChangesAsync();
        });

        // A second device's product (or an app bug) with the same code is refused by the unique index.
        await Should.ThrowAsync<DbUpdateException>(() => _db.WithDbAsync(async db =>
        {
            var b = new Product(Guid.CreateVersion7(), tenant, "B", "B", null, ProductType.Stock, pc, vat, null, null, false, now);
            b.AddBarcode("4800016644306", pc, now);
            db.Products.Add(b);
            return await db.SaveChangesAsync();
        }));
    }

    [Fact]
    public async Task Upgrading_a_sprint_02_database_adds_the_catalog_and_new_permissions()
    {
        await _db.CreateBusinessAsync();
        var usersBefore = await _db.WithDbAsync(db => db.Users.CountAsync());

        // Roll back to Sprint 02 (drops the catalog tables) and remove the permissions that did not exist then.
        await _db.ClearBuiltInListsAsync();
        await _db.WithDbAsync(async db =>
        {
            await db.GetService<IMigrator>().MigrateAsync("20261212050604_S2_Identity");
            await db.Database.ExecuteSqlRawAsync("DELETE FROM role_permissions WHERE permission_key IN ('catalog.manage', 'prices.manage')");
            return 0;
        });
        var dir = _db.Directory;
        var keys = _db.Keys;
        await _db.DisposeAsync();
        SqliteConnection.ClearAllPools();
        var backupsBefore = Directory.GetFiles(dir, "*.bak").Length;

        // App update: the initializer backs up the file and applies S3_Catalog; the app then runs the startup upgrade.
        _db = await LocalDatabase.CreateAsync(dir, keys);
        await InScopeAsync(async sp =>
        {
            await sp.GetRequiredService<StartupUpgradeHandler>().RunAsync();
            return 0;
        });

        Directory.GetFiles(dir, "*.bak").Length.ShouldBe(backupsBefore + 1);
        (await _db.WithDbAsync(db => db.Users.CountAsync())).ShouldBe(usersBefore);
        (await _db.WithDbAsync(db => db.Units.CountAsync())).ShouldBe(LocalDatabase.SeededUnitCount);
        (await _db.WithDbAsync(db => db.PriceLists.CountAsync())).ShouldBe(1);
        var roles = await _db.WithDbAsync(db => db.Roles.ToListAsync());
        roles.Single(r => r.Code == SystemRoles.Manager).PermissionKeys.ShouldContain(Permissions.CatalogManage);
        roles.Single(r => r.Code == SystemRoles.Manager).PermissionKeys.ShouldContain(Permissions.PricesManage);
        roles.Single(r => r.Code == SystemRoles.Cashier).PermissionKeys.ShouldNotContain(Permissions.CatalogManage);
        (await _db.WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "role.permissions_upgraded"))).ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Barcode_lookup_stays_under_100_ms_with_20000_products()
    {
        await _db.CreateBusinessAsync();
        await SignInOwnerAsync();
        var tenant = await _db.WithDbAsync(db => db.Tenants.Select(t => t.Id).SingleAsync());
        var pc = await UnitAsync("PC");
        var vat = await TaxAsync("VAT");
        var list = await _db.WithDbAsync(db => db.PriceLists.Select(l => l.Id).SingleAsync());
        var now = DateTimeOffset.UtcNow.AddMinutes(-1);
        const int count = 20_000;

        for (var batch = 0; batch < count / 5_000; batch++)
        {
            await _db.WithDbAsync(async db =>
            {
                db.ChangeTracker.AutoDetectChangesEnabled = false;
                for (var i = batch * 5_000; i < (batch + 1) * 5_000; i++)
                {
                    var p = new Product(Guid.CreateVersion7(), tenant, $"SKU-{i:00000}", $"Test product number {i}", null, ProductType.Stock,
                        pc, vat, null, null, false, now);
                    p.AddBarcode(BarcodeRules.InStoreEan13(21, i), pc, now);
                    db.Products.Add(p);
                    db.ProductPrices.Add(new ProductPrice(Guid.CreateVersion7(), tenant, list, p.Id, pc, new Money(10 + (i % 100)), now, now,
                        null));
                }

                return await db.SaveChangesAsync();
            });
        }

        await using var scope = _db.Services.CreateAsyncScope();
        var lookup = scope.ServiceProvider.GetRequiredService<ProductLookup>();
        (await lookup.FindByBarcodeAsync(BarcodeRules.InStoreEan13(21, 1))).ShouldNotBeNull(); // warm-up

        // Median of single lookups, so one slow moment on a shared CI runner does not fail the check.
        const int lookups = 21;
        var times = new List<long>();
        for (var i = 0; i < lookups; i++)
        {
            var watch = Stopwatch.StartNew();
            var hit = await lookup.FindByBarcodeAsync(BarcodeRules.InStoreEan13(21, (i * 997) % count));
            watch.Stop();
            times.Add(watch.ElapsedMilliseconds);
            hit.ShouldNotBeNull();
            hit.Price.ShouldNotBeNull();
        }

        times.Order().ElementAt(lookups / 2).ShouldBeLessThan(100);

        var searchWatch = Stopwatch.StartNew();
        (await lookup.SearchAsync("number 1999")).ShouldNotBeEmpty();
        searchWatch.ElapsedMilliseconds.ShouldBeLessThan(500);
    }
}

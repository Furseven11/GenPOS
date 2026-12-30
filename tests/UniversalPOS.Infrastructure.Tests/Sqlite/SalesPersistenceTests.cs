using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

[Collection(SpeedCollection.Name)]
public sealed class SalesPersistenceTests : IAsyncLifetime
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

    private Task<T> CheckoutAsync<T>(Func<CheckoutHandler, Task<T>> action) => InScopeAsync(sp => action(sp.GetRequiredService<CheckoutHandler>()));

    private async Task SetUpAsync()
    {
        await _db.CreateBusinessAsync();
        await InScopeAsync(async sp => await sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername,
            LocalDatabase.OwnerPin));
        await InScopeAsync(async sp => { await TestShift.EnsureOpenAsync(sp); return 0; });
    }

    private Task<Guid> UnitAsync(string code) => _db.WithDbAsync(db => db.Units.Where(u => u.Code == code).Select(u => u.Id).SingleAsync());

    private Task<Guid> TaxAsync(string code) => _db.WithDbAsync(db => db.TaxCategories.Where(t => t.Code == code).Select(t => t.Id).SingleAsync());

    /// <summary>Rice ₱50/KG and ₱1,200/SACK with a 10-sack break at ₱1,150; 20 sacks delivered at ₱1,000.</summary>
    private async Task<(Guid Rice, Guid Kg, Guid Sack)> RiceAsync()
    {
        var kg = await UnitAsync("KG");
        var sack = await UnitAsync("SACK");
        var exempt = await TaxAsync(DefaultTaxCategories.VatExempt);
        var rice = await InScopeAsync(async sp =>
        {
            var products = sp.GetRequiredService<ProductManagementHandler>();
            var id = await products.CreateAsync(new CreateProductCommand("RICE", "Dinorado rice", null, ProductType.Stock, kg, exempt, null, null,
                false, null, 50m));
            await products.AddPackSizeAsync(new AddPackSizeCommand(id, sack, 25m));
            await sp.GetRequiredService<PriceManagementHandler>().SetPriceAsync(new SetPriceCommand(id, sack, 1200m));
            await sp.GetRequiredService<ProductSalesSetupHandler>().SetPriceBreaksAsync(new SetPriceBreaksCommand(id, sack, [new(10, 1150)]));
            await sp.GetRequiredService<InventoryHandler>().SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, "NFA", null,
                null, null, [new StockLineInput(id, sack, 20, 1000m)], Post: true));
            return id;
        });
        return (rice, kg, sack);
    }

    [Fact]
    public async Task A_sale_round_trips_with_lines_payments_ledger_outbox_and_audit_and_a_void_puts_stock_back()
    {
        await SetUpAsync();
        var (rice, kg, sack) = await RiceAsync();
        var outboxBefore = await _db.WithDbAsync(db => db.SyncOutbox.CountAsync());
        var cart = new CartInput(PriceMode.Auto, [new CartLineInput(rice, sack, 10), new CartLineInput(rice, kg, 2.5m)]);

        var result = await CheckoutAsync(c => c.CompleteAsync(new CompleteSaleCommand(cart,
            [new TenderInput("GCASH", 10000, "REF-1"), new TenderInput("CASH", 2000)])));

        result.Total.ShouldBe(11625m); // 10 × 1,150 + 2.5 × 50
        result.Change.ShouldBe(375m);
        var sale = await _db.WithDbAsync(db => db.Sales.SingleAsync());
        sale.Lines.Count.ShouldBe(2);
        sale.Lines[0].PriceSource.ShouldBe(LinePriceSource.Break);
        sale.Lines[0].QuantityInBase.Value.ShouldBe(250m);
        sale.Lines[1].Quantity.Value.ShouldBe(2.5m);
        sale.Payments.Count.ShouldBe(2);
        sale.Payments.Single(p => p.MethodCode == "GCASH").Reference.ShouldBe("REF-1");
        sale.CostTotal.Amount.ShouldBe(10100m); // 252.5 KG × ₱40
        (await _db.WithDbAsync(db => db.StockBalances.SingleAsync(b => b.ProductId == rice))).OnHand.Value.ShouldBe(247.5m);
        (await _db.WithDbAsync(db => db.StockMovements.CountAsync(m => m.DocumentId == sale.Id))).ShouldBe(2);
        (await _db.WithDbAsync(db => db.SyncOutbox.CountAsync())).ShouldBe(outboxBefore + 1);
        (await _db.WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "sale.completed"))).ShouldBe(1);

        var day = await InScopeAsync(sp => sp.GetRequiredService<SalesQueries>().ListDayAsync());
        day.Rows.Single().Number.ShouldBe(result.Number);
        day.ByMethod.Sum(m => m.Amount).ShouldBe(11625m);

        var voidNumber = await CheckoutAsync(c => c.VoidAsync(new VoidSaleCommand(result.SaleId, "Customer changed mind")));

        voidNumber.ShouldBe("0000000001");
        (await _db.WithDbAsync(db => db.Sales.SingleAsync())).Status.ShouldBe(SaleStatus.Voided);
        (await _db.WithDbAsync(db => db.StockBalances.SingleAsync(b => b.ProductId == rice))).OnHand.Value.ShouldBe(500m);
        var ledger = await _db.WithDbAsync(db => db.StockMovements.Where(m => m.ProductId == rice).ToListAsync());
        ledger.Sum(m => m.QuantityDelta.Value).ShouldBe(500m);
        var receipt = ReceiptBuilder.ToText(await CheckoutAsync(c => c.ReprintAsync(result.SaleId, PaperWidth.Mm80)));
        receipt.ShouldContain(l => l.Contains("VOIDED", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failure_while_saving_a_sale_writes_nothing()
    {
        await SetUpAsync();
        var (rice, kg, _) = await RiceAsync();
        var outboxBefore = await _db.WithDbAsync(db => db.SyncOutbox.CountAsync());
        var auditBefore = await _db.WithDbAsync(db => db.AuditLogs.CountAsync());
        var movementsBefore = await _db.WithDbAsync(db => db.StockMovements.CountAsync());
        await _db.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER fail_payments BEFORE INSERT ON sale_payments BEGIN SELECT RAISE(ABORT, 'disk full'); END;"));

        await Should.ThrowAsync<DbUpdateException>(() => CheckoutAsync(c => c.CompleteAsync(new CompleteSaleCommand(
            new CartInput(PriceMode.Auto, [new CartLineInput(rice, kg, 3)]), [new TenderInput("CASH", 150)]))));

        (await _db.WithDbAsync(db => db.Sales.CountAsync())).ShouldBe(0);
        (await _db.WithDbAsync(db => db.StockMovements.CountAsync())).ShouldBe(movementsBefore);
        (await _db.WithDbAsync(db => db.StockBalances.SingleAsync(b => b.ProductId == rice))).OnHand.Value.ShouldBe(500m);
        (await _db.WithDbAsync(db => db.SyncOutbox.CountAsync())).ShouldBe(outboxBefore);
        (await _db.WithDbAsync(db => db.AuditLogs.CountAsync())).ShouldBe(auditBefore);

        // The number was not used up: the next sale gets 000001.
        await _db.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_payments"));
        var ok = await CheckoutAsync(c => c.CompleteAsync(new CompleteSaleCommand(
            new CartInput(PriceMode.Auto, [new CartLineInput(rice, kg, 3)]), [new TenderInput("CASH", 150)])));
        ok.Number.ShouldEndWith("-000001");
    }

    [Fact]
    public async Task Held_carts_and_product_photos_persist()
    {
        await SetUpAsync();
        var (rice, kg, _) = await RiceAsync();

        var id = await CheckoutAsync(c => c.HoldAsync(new HoldCartCommand(new CartInput(PriceMode.WholesaleAll, [new CartLineInput(rice, kg, 1.25m)]))));
        await InScopeAsync(async sp =>
        {
            await sp.GetRequiredService<ProductSalesSetupHandler>().SetImageAsync(new SetProductImageCommand(rice, "rice.jpg"));
            return 0;
        });

        (await CheckoutAsync(c => c.ListHeldAsync())).Single().Id.ShouldBe(id);
        var cart = await CheckoutAsync(c => c.ResumeAsync(id));
        cart.PriceMode.ShouldBe(PriceMode.WholesaleAll);
        cart.Lines.Single().Quantity.ShouldBe(1.25m);
        (await _db.WithDbAsync(db => db.HeldCarts.CountAsync())).ShouldBe(0);
        (await _db.WithDbAsync(db => db.Products.SingleAsync(p => p.Id == rice))).ImageFile.ShouldBe("rice.jpg");
    }

    [Fact]
    public async Task Upgrading_a_sprint_04_database_adds_sales_tables_and_permissions()
    {
        await SetUpAsync();
        var (rice, _, _) = await RiceAsync();

        await _db.WithDbAsync(async db =>
        {
            await db.GetService<IMigrator>().MigrateAsync("20261212085300_S4_Inventory");
            await db.Database.ExecuteSqlRawAsync("DELETE FROM role_permissions WHERE permission_key LIKE 'sales.%'");
            await db.Database.ExecuteSqlRawAsync("UPDATE app_settings SET value = '3' WHERE key = 'identity.permission_catalog_version'");
            return 0;
        });
        var dir = _db.Directory;
        var keys = _db.Keys;
        await _db.DisposeAsync();
        SqliteConnection.ClearAllPools();

        _db = await LocalDatabase.CreateAsync(dir, keys);
        await InScopeAsync(async sp =>
        {
            await sp.GetRequiredService<StartupUpgradeHandler>().RunAsync();
            return 0;
        });

        (await _db.WithDbAsync(db => db.StockBalances.SingleAsync(b => b.ProductId == rice))).OnHand.Value.ShouldBe(500m);
        (await _db.WithDbAsync(db => db.Sales.CountAsync())).ShouldBe(0);
        (await _db.WithDbAsync(db => db.PriceBreaks.CountAsync())).ShouldBe(0); // the S4 downgrade dropped the table
        var roles = await _db.WithDbAsync(db => db.Roles.ToListAsync());
        roles.Single(r => r.Code == SystemRoles.Cashier).PermissionKeys.ShouldContain(Permissions.SalesSell);
        roles.Single(r => r.Code == SystemRoles.Cashier).PermissionKeys.ShouldNotContain(Permissions.SalesVoid);
        roles.Single(r => r.Code == SystemRoles.Manager).PermissionKeys.ShouldContain(Permissions.SalesVoid);
    }

    [Fact]
    public async Task A_20_line_sale_completes_under_300_ms_with_20000_products()
    {
        await SetUpAsync();
        var tenant = await _db.WithDbAsync(db => db.Tenants.Select(t => t.Id).SingleAsync());
        var branch = await _db.WithDbAsync(db => db.Branches.Select(b => b.Id).SingleAsync());
        var pc = await UnitAsync("PC");
        var vat = await TaxAsync(DefaultTaxCategories.Vat);
        await InScopeAsync(sp => sp.GetRequiredService<ProductManagementHandler>().CreateAsync(new CreateProductCommand("FIRST", "First", null,
            ProductType.Stock, pc, vat, null, null, false, null, 1m)));
        var list = await _db.WithDbAsync(db => db.PriceLists.Select(l => l.Id).SingleAsync());
        var now = DateTimeOffset.UtcNow.AddDays(-1);
        var ids = new List<Guid>();
        for (var batch = 0; batch < 10; batch++)
        {
            await _db.WithDbAsync(async db =>
            {
                db.ChangeTracker.AutoDetectChangesEnabled = false;
                for (var i = batch * 2_000; i < (batch + 1) * 2_000; i++)
                {
                    var p = new Product(Guid.CreateVersion7(), tenant, $"SKU-{i:00000}", $"Test product number {i}", null, ProductType.Stock,
                        pc, vat, null, null, false, now);
                    db.Products.Add(p);
                    db.ProductPrices.Add(new ProductPrice(Guid.CreateVersion7(), tenant, list, p.Id, pc, new Money(10m + (i % 50)), now, now, null));
                    var balance = new StockBalance(Guid.CreateVersion7(), tenant, branch, p.Id, BusinessArea.Store, now);
                    balance.ReceiveIn(new Quantity(100m), new Money(7m), now);
                    db.StockBalances.Add(balance);
                    if (i % 997 == 0)
                    {
                        ids.Add(p.Id);
                    }
                }

                return await db.SaveChangesAsync();
            });
        }

        var lines = ids.Take(20).Select(id => new CartLineInput(id, pc, 2)).ToList();
        lines.Count.ShouldBe(20);
        var cart = new CartInput(PriceMode.Auto, lines);
        await CheckoutAsync(c => c.CompleteAsync(new CompleteSaleCommand(cart, [new TenderInput("CASH", 5000)]))); // warm-up

        var watch = Stopwatch.StartNew();
        var result = await CheckoutAsync(c => c.CompleteAsync(new CompleteSaleCommand(cart, [new TenderInput("CASH", 5000)])));
        watch.Stop();

        result.Number.ShouldEndWith("-000002");
        watch.ElapsedMilliseconds.ShouldBeLessThan(300);
        (await _db.WithDbAsync(db => db.StockMovements.CountAsync(m => m.Type == StockMovementType.Sale))).ShouldBe(40);
    }
}

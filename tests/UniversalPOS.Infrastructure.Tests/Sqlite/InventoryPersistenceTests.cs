using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

[Collection(SpeedCollection.Name)]
public sealed class InventoryPersistenceTests : IAsyncLifetime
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

    private Task<T> InventoryAsync<T>(Func<InventoryHandler, Task<T>> action) =>
        InScopeAsync(sp => action(sp.GetRequiredService<InventoryHandler>()));

    private async Task SetUpAsync()
    {
        await _db.CreateBusinessAsync();
        await InScopeAsync(async sp => await sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername,
            LocalDatabase.OwnerPin));
    }

    private Task<Guid> UnitAsync(string code) => _db.WithDbAsync(db => db.Units.Where(u => u.Code == code).Select(u => u.Id).SingleAsync());

    private async Task<Guid> RiceAsync()
    {
        var kg = await UnitAsync("KG");
        var sack = await UnitAsync("SACK");
        var vat = await _db.WithDbAsync(db => db.TaxCategories.Where(t => t.Code == "VAT").Select(t => t.Id).SingleAsync());
        return await InScopeAsync(async sp =>
        {
            var products = sp.GetRequiredService<ProductManagementHandler>();
            var id = await products.CreateAsync(new CreateProductCommand("RICE", "Dinorado rice", null, ProductType.Stock, kg, vat, null, null,
                false));
            await products.AddPackSizeAsync(new AddPackSizeCommand(id, sack, 25m));
            return id;
        });
    }

    private async Task<string> DeliverAsync(Guid product, Guid unit, decimal qty, decimal cost) =>
        await InventoryAsync(async inv =>
        {
            var id = await inv.CreateDraftAsync(new CreateStockDocumentCommand(StockDocumentType.Delivery));
            await inv.SaveDraftAsync(new SaveStockDocumentCommand(id, "NFA Trading", "DR-1001", null, null,
                [new StockLineInput(product, unit, qty, cost)]));
            return await inv.PostAsync(new PostStockDocumentCommand(id));
        });

    [Fact]
    public async Task Delivery_posts_ledger_balance_lot_outbox_and_audit_and_numbers_run_on()
    {
        await SetUpAsync();
        var rice = await RiceAsync();
        var sack = await UnitAsync("SACK");
        var outboxBefore = await _db.WithDbAsync(db => db.SyncOutbox.CountAsync());

        var first = await DeliverAsync(rice, sack, 2m, 1250m);
        var second = await DeliverAsync(rice, sack, 2m, 1350m);

        first.ShouldEndWith("-000001");
        second.ShouldEndWith("-000002");
        var balance = await _db.WithDbAsync(db => db.StockBalances.SingleAsync(b => b.ProductId == rice));
        balance.OnHand.Value.ShouldBe(100m);
        balance.AverageCost.Amount.ShouldBe(52m);
        (await _db.WithDbAsync(db => db.StockMovements.CountAsync(m => m.ProductId == rice))).ShouldBe(2);
        (await _db.WithDbAsync(db => db.CostLots.CountAsync(l => l.ProductId == rice))).ShouldBe(2);
        (await _db.WithDbAsync(db => db.SyncOutbox.CountAsync())).ShouldBe(outboxBefore + 2);
        (await _db.WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "stock.delivery_posted"))).ShouldBe(2);

        // The ledger rebuilds the balance exactly.
        var sum = await _db.WithDbAsync(async db => (await db.StockMovements.Where(m => m.ProductId == rice).ToListAsync())
            .Sum(m => m.QuantityDelta.Value));
        sum.ShouldBe(balance.OnHand.Value);
    }

    [Fact]
    public async Task Draft_lines_can_be_replaced_and_drafts_deleted()
    {
        await SetUpAsync();
        var rice = await RiceAsync();
        var kg = await UnitAsync("KG");
        var id = await InventoryAsync(inv => inv.CreateDraftAsync(new CreateStockDocumentCommand(StockDocumentType.Delivery)));

        await InventoryAsync(async inv =>
        {
            await inv.SaveDraftAsync(new SaveStockDocumentCommand(id, null, null, null, null,
                [new StockLineInput(rice, kg, 5m, 50m), new StockLineInput(rice, kg, 6m, 51m)]));
            return 0;
        });
        await InventoryAsync(async inv =>
        {
            await inv.SaveDraftAsync(new SaveStockDocumentCommand(id, "Supplier", null, null, null, [new StockLineInput(rice, kg, 7m, 52m)]));
            return 0;
        });

        var doc = await _db.WithDbAsync(db => db.StockDocuments.SingleAsync(d => d.Id == id));
        doc.Lines.Count.ShouldBe(1);
        doc.Lines[0].Quantity.Value.ShouldBe(7m);
        doc.Supplier.ShouldBe("Supplier");

        await InventoryAsync(async inv =>
        {
            await inv.DeleteDraftAsync(new DeleteStockDraftCommand(id));
            return 0;
        });
        (await _db.WithDbAsync(db => db.StockDocuments.CountAsync())).ShouldBe(0);
        (await _db.WithDbAsync(db => db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS \"Value\" FROM stock_document_lines").SingleAsync()))
            .ShouldBe(0);
    }

    [Fact]
    public async Task Count_and_reversal_round_trip()
    {
        await SetUpAsync();
        var rice = await RiceAsync();
        var kg = await UnitAsync("KG");
        await DeliverAsync(rice, kg, 30m, 50m);

        var countId = await InventoryAsync(inv => inv.StartCountAsync(new StartCountCommand(null, Blind: true)));
        await InventoryAsync(async inv =>
        {
            await inv.SetCountedAsync(new SetCountedCommand(countId, rice, 28.5m));
            return 0;
        });
        await InventoryAsync(inv => inv.PostAsync(new PostStockDocumentCommand(countId)));
        (await _db.WithDbAsync(db => db.StockBalances.SingleAsync(b => b.ProductId == rice))).OnHand.Value.ShouldBe(28.5m);

        var adjust = await InventoryAsync(async inv =>
        {
            var id = await inv.CreateDraftAsync(new CreateStockDocumentCommand(StockDocumentType.Adjustment));
            await inv.SaveDraftAsync(new SaveStockDocumentCommand(id, null, null, AdjustmentReason.Damage, null,
                [new StockLineInput(rice, kg, 2m, Direction: StockLineDirection.Out)]));
            await inv.PostAsync(new PostStockDocumentCommand(id));
            return id;
        });
        await InventoryAsync(inv => inv.ReverseAsync(new ReverseStockDocumentCommand(adjust)));

        (await _db.WithDbAsync(db => db.StockBalances.SingleAsync(b => b.ProductId == rice))).OnHand.Value.ShouldBe(28.5m);
        (await _db.WithDbAsync(db => db.StockDocuments.SingleAsync(d => d.Id == adjust))).Status.ShouldBe(StockDocumentStatus.Reversed);
        var details = await InScopeAsync(sp => sp.GetRequiredService<InventoryQueries>().GetProductStockAsync(rice));
        details.Movements.Count.ShouldBe(4);
        details.OnHandText.ShouldBe("1 SACK + 3.5 KG");
    }

    [Fact]
    public async Task A_failed_post_leaves_nothing_behind()
    {
        await SetUpAsync();
        var rice = await RiceAsync();
        var kg = await UnitAsync("KG");
        await DeliverAsync(rice, kg, 3m, 50m);

        await Should.ThrowAsync<UniversalPOS.Application.Common.ValidationException>(() => InventoryAsync(async inv =>
        {
            var id = await inv.CreateDraftAsync(new CreateStockDocumentCommand(StockDocumentType.Adjustment));
            await inv.SaveDraftAsync(new SaveStockDocumentCommand(id, null, null, AdjustmentReason.Damage, null,
                [new StockLineInput(rice, kg, 5m, Direction: StockLineDirection.Out)]));
            return await inv.PostAsync(new PostStockDocumentCommand(id));
        }));

        (await _db.WithDbAsync(db => db.StockBalances.SingleAsync(b => b.ProductId == rice))).OnHand.Value.ShouldBe(3m);
        (await _db.WithDbAsync(db => db.StockMovements.CountAsync())).ShouldBe(1);
    }

    [Fact]
    public async Task Csv_stock_columns_post_opening_stock_and_reorder_levels_in_one_transaction()
    {
        await SetUpAsync();
        const string csv = "sku,name,unit,qty_in_base,type,opening_qty,opening_cost,reorder_level\n"
                           + "RICE,Dinorado rice,KG,,stock,,,50\nRICE,,SACK,25,,4,1250,\nSOAP,Bath soap,PC,,stock,12,18.50,6\n";
        (await InScopeAsync(sp => sp.GetRequiredService<CatalogCsvHandler>().ImportAsync(csv))).CanImport.ShouldBeTrue();

        var result = await InScopeAsync(sp => sp.GetRequiredService<StockCsvImporter>().ImportAsync(csv));

        result.Number.ShouldNotBeNull();
        var balances = await _db.WithDbAsync(db => db.StockBalances.ToListAsync());
        balances.Count.ShouldBe(2);
        balances.Sum(b => b.OnHand.Value).ShouldBe(112m);
        balances.Count(b => b.ReorderLevel.Value > 0).ShouldBe(2);
        (await _db.WithDbAsync(db => db.StockMovements.CountAsync())).ShouldBe(2);
    }

    [Fact]
    public async Task Upgrading_a_sprint_03_database_adds_inventory_tables_units_and_permissions()
    {
        await _db.CreateBusinessAsync();
        var productsBefore = await _db.WithDbAsync(db => db.Products.CountAsync());

        await _db.WithDbAsync(async db =>
        {
            await db.GetService<IMigrator>().MigrateAsync("20261212072703_S3_Catalog");
            await db.Database.ExecuteSqlRawAsync("DELETE FROM role_permissions WHERE permission_key LIKE 'inventory.%'");
            await db.Database.ExecuteSqlRawAsync("DELETE FROM units WHERE code IN ('SACK', 'TRAY', 'DOZEN', 'BUNDLE', 'BOTTLE', 'CAN')");
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE app_settings SET value = '2' WHERE key = 'identity.permission_catalog_version'");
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

        (await _db.WithDbAsync(db => db.Products.CountAsync())).ShouldBe(productsBefore);
        (await _db.WithDbAsync(db => db.StockMovements.CountAsync())).ShouldBe(0);
        (await _db.WithDbAsync(db => db.Units.CountAsync())).ShouldBe(LocalDatabase.SeededUnitCount);
        var roles = await _db.WithDbAsync(db => db.Roles.ToListAsync());
        roles.Single(r => r.Code == SystemRoles.Manager).PermissionKeys.ShouldContain(Permissions.InventoryAdjust);
        roles.Single(r => r.Code == SystemRoles.Cashier).PermissionKeys.ShouldContain(Permissions.InventoryView);
        roles.Single(r => r.Code == SystemRoles.Cashier).PermissionKeys.ShouldNotContain(Permissions.InventoryCostsView);
    }

    [Fact]
    public async Task Stock_list_stays_under_300_ms_with_20000_products_and_200000_movements()
    {
        await SetUpAsync();
        var tenant = await _db.WithDbAsync(db => db.Tenants.Select(t => t.Id).SingleAsync());
        var branch = await _db.WithDbAsync(db => db.Branches.Select(b => b.Id).SingleAsync());
        var device = await _db.WithDbAsync(db => db.Devices.Select(d => d.Id).SingleAsync());
        var user = await _db.WithDbAsync(db => db.Users.Select(u => u.Id).FirstAsync());
        var pc = await UnitAsync("PC");
        var vat = await _db.WithDbAsync(db => db.TaxCategories.Where(t => t.Code == "VAT").Select(t => t.Id).SingleAsync());
        var now = DateTimeOffset.UtcNow.AddDays(-1);
        const int products = 20_000;
        const int movementsEach = 10;

        for (var batch = 0; batch < products / 2_000; batch++)
        {
            await _db.WithDbAsync(async db =>
            {
                db.ChangeTracker.AutoDetectChangesEnabled = false;
                for (var i = batch * 2_000; i < (batch + 1) * 2_000; i++)
                {
                    var p = new Product(Guid.CreateVersion7(), tenant, $"SKU-{i:00000}", $"Test product number {i}", null, ProductType.Stock,
                        pc, vat, null, null, false, now);
                    db.Products.Add(p);
                    var balance = new StockBalance(Guid.CreateVersion7(), tenant, branch, p.Id, BusinessArea.Store, now);
                    for (var m = 0; m < movementsEach; m++)
                    {
                        balance.ReceiveIn(new Quantity(1m + m), new Money(10m), now);
                        db.StockMovements.Add(new StockMovement(Guid.CreateVersion7(), tenant, branch, device, user, p.Id, BusinessArea.Store,
                            StockMovementType.Receipt, new Quantity(1m + m), pc, new Quantity(1m + m), new Money(10m), null, null, null,
                            now.AddMinutes(m), null));
                    }

                    db.StockBalances.Add(balance);
                }

                return await db.SaveChangesAsync();
            });
        }

        await using var scope = _db.Services.CreateAsyncScope();
        var queries = scope.ServiceProvider.GetRequiredService<InventoryQueries>();
        await queries.ListStockAsync("number 1"); // warm-up

        var watch = Stopwatch.StartNew();
        var result = await queries.ListStockAsync("number 1999");
        var all = await queries.ListStockAsync(null, filter: StockFilter.Low);
        watch.Stop();
        result.Rows.ShouldNotBeEmpty();
        all.Rows.ShouldBeEmpty();
        all.TotalValue.ShouldBe(20_000 * 550m); // 55 units at 10.00 each
        all.LowCount.ShouldBe(0);
        all.OutCount.ShouldBe(0);
        (watch.ElapsedMilliseconds / 2).ShouldBeLessThan(300);

        var productId = result.Rows[0].ProductId;
        var historyWatch = Stopwatch.StartNew();
        (await queries.GetProductStockAsync(productId)).Movements.Count.ShouldBe(movementsEach);
        historyWatch.ElapsedMilliseconds.ShouldBeLessThan(300);
    }
}

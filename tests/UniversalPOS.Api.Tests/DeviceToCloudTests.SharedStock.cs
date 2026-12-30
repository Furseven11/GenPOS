using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Devices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sales;
using UniversalPOS.Application.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Api.Tests;

/// <summary>The internet of one test device: refuses every request while it is off.</summary>
internal sealed class OfflineSwitch(OfflineSwitch.State state) : DelegatingHandler
{
    internal sealed class State
    {
        public volatile bool Offline;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        state.Offline ? throw new HttpRequestException("offline") : base.SendAsync(request, cancellationToken);
}

/// <summary>Several tills of one store share one stock (docs/SPRINT-20.md): real devices, real API, real PostgreSQL.</summary>
public sealed partial class DeviceToCloudTests
{
    private static ISyncService SyncOf(ServiceProvider device) => device.GetRequiredService<ISyncService>();

    private static void Internet(ServiceProvider device, bool on) => device.GetRequiredService<OfflineSwitch.State>().Offline = !on;

    private async Task<ServiceProvider> JoinTillAsync(string code, string branch, string user)
    {
        var device = await NewDeviceAsync();
        var joinCode = await TestDevice.CreateCodeAsync(factory, ActivationCodeKind.JoinBranch, code, branch);
        await In(device, sp => sp.GetRequiredService<DeviceCloudLinkHandler>()
            .JoinAccountAsync(new JoinAccountCommand(joinCode, "Till " + user, DevicePlatform.Android, "0.34.0")));
        await In(device, sp => sp.GetRequiredService<FirstUserHandler>().CreateAsync(new FirstUserInput(user, user, "246801", user + "-password-1")));
        await In(device, sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(user, "246801"));
        return device;
    }

    private static Task<(Guid Product, Guid Unit)> NewStockItemAsync(ServiceProvider device, string sku) => In(device, async sp =>
    {
        var db = sp.GetRequiredService<LocalDbContext>();
        var unit = await db.Units.Where(u => u.Code == "PC").Select(u => u.Id).SingleAsync();
        var vat = await db.TaxCategories.Where(t => t.Code == "VAT").Select(t => t.Id).SingleAsync();
        return (await sp.GetRequiredService<ProductManagementHandler>().CreateAsync(new CreateProductCommand(sku, "Item " + sku, null, ProductType.Stock, unit, vat,
            null, null, false, null, 50m)), unit);
    });

    private static Task<Guid> StockAsync(ServiceProvider device, StockDocumentType type, Guid product, Guid unit, decimal quantity, decimal? cost = null,
        StockLineDirection direction = StockLineDirection.In) => In(device, async sp =>
        (await sp.GetRequiredService<InventoryHandler>().SaveAsync(new EditStockDocumentCommand(null, type, null, null,
            type == StockDocumentType.Adjustment ? AdjustmentReason.Other : null, null, [new StockLineInput(product, unit, quantity, cost, direction)], true))).DocumentId);

    private static Task<Guid> SellOneItemAsync(ServiceProvider device, Guid product, Guid unit, decimal quantity) => In(device, async sp =>
    {
        var shifts = sp.GetRequiredService<ShiftHandler>();
        if ((await shifts.GetStatusAsync()).Open is null)
        {
            await shifts.OpenAsync(new OpenShiftCommand(1000m));
        }

        return (await sp.GetRequiredService<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(
            new CartInput(PriceMode.Auto, [new CartLineInput(product, unit, quantity)]), [new TenderInput("CASH", 100_000m)]))).SaleId;
    });

    private static Task<Dictionary<Guid, (decimal OnHand, decimal Cost, long Count)>> StockOfAsync(ServiceProvider device) => In(device, async sp =>
        (await sp.GetRequiredService<LocalDbContext>().StockBalances.AsNoTracking().ToListAsync())
            .ToDictionary(b => b.ProductId, b => (b.OnHand.Value, b.AverageCost.Amount, b.MovementCount)));

    private static Task<Dictionary<(Guid, BusinessArea), (decimal OnHand, decimal Cost, long Count)>> StockByServiceAsync(ServiceProvider device) => In(device, async sp =>
        (await sp.GetRequiredService<LocalDbContext>().StockBalances.AsNoTracking().ToListAsync())
            .ToDictionary(b => (b.ProductId, b.Area), b => (b.OnHand.Value, b.AverageCost.Amount, b.MovementCount)));

    private async Task SyncAllAsync(params ServiceProvider[] devices)
    {
        // Up from every till, then down on every till.
        foreach (var round in Enumerable.Range(0, 2))
        {
            foreach (var device in devices)
            {
                (await SyncOf(device).SyncNowAsync()).Error.ShouldBeNull();
            }

            await ProcessInboxAsync();
        }
    }

    /// <summary>Every till, its own ledger and the server say the same.</summary>
    private async Task ShouldAgreeAsync(Guid branch, params ServiceProvider[] devices)
    {
        await using var all = new Infrastructure.Postgres.Persistence.CloudDbContext(UniversalPOS.TestSupport.CloudTestDatabase.CloudOptions(factory.ConnectionString));
        var server = await all.StockBalances.AsNoTracking().Where(b => b.BranchId == branch).ToDictionaryAsync(b => (b.ProductId, b.Area), b => (b.OnHand, b.AverageCost, b.MovementCount));
        var sums = await all.StockMovements.AsNoTracking().Where(m => m.BranchId == branch).GroupBy(m => new { m.ProductId, m.Area })
            .Select(g => new { g.Key, Sum = g.Sum(m => m.QuantityDelta) }).ToDictionaryAsync(g => (g.Key.ProductId, g.Key.Area), g => g.Sum);
        server.ToDictionary(x => x.Key, x => x.Value.OnHand).ShouldBe(sums, ignoreOrder: true);
        foreach (var device in devices)
        {
            (await StockByServiceAsync(device)).ShouldBe(server, ignoreOrder: true);
            var ledger = await In(device, sp => sp.GetRequiredService<ISharedStockStore>().LedgerTotalsAsync(branch));
            ledger.ToDictionary(x => x.Key, x => x.Value.OnHand).ShouldBe(sums, ignoreOrder: true);
        }
    }

    [Fact]
    public async Task Stock_added_on_one_till_shows_on_the_other_and_a_sale_there_comes_back()
    {
        var (laptop, code, ids) = await LinkedBusinessAsync("SS");
        var (item, pc) = await NewStockItemAsync(laptop, "500001");
        await SyncAllAsync(laptop);
        var z108 = await JoinTillAsync(code, "MAIN", "zoe");
        await SyncAllAsync(laptop, z108);

        await StockAsync(laptop, StockDocumentType.Delivery, item, pc, 24m, 30m);
        await SyncAllAsync(laptop, z108);
        (await StockOfAsync(z108))[item].ShouldBe((24m, 30m, 1));

        var sale = await SellOneItemAsync(z108, item, pc, 3m);
        await SyncAllAsync(laptop, z108);
        (await StockOfAsync(laptop))[item].OnHand.ShouldBe(21m);

        await In(z108, sp => sp.GetRequiredService<CheckoutHandler>().VoidAsync(new VoidSaleCommand(sale, "Wrong item")));
        await SyncAllAsync(laptop, z108);
        await ShouldAgreeAsync(ids.BranchId, laptop, z108);

        // The history on the other till says what happened and that it was another till.
        var history = await In(laptop, sp => sp.GetRequiredService<InventoryQueries>().GetProductStockAsync(item));
        history.OnHand.ShouldBe(24m);
        history.Movements.Count.ShouldBe(3);
        history.Movements.Count(m => m.OtherTill).ShouldBe(2);

        // Asking for everything again adds nothing.
        await In(z108, sp => sp.GetRequiredService<Application.Abstractions.Persistence.IUnitOfWork>()
            .ExecuteAsync(ct => sp.GetRequiredService<ISharedStockStore>().SetCursorAsync("stock", 0, DateTimeOffset.UtcNow, ct)));
        (await SyncOf(z108).SyncNowAsync()).Error.ShouldBeNull();
        await ShouldAgreeAsync(ids.BranchId, laptop, z108);
        (await CountAsync("SELECT COUNT(*) FROM reporting.stock_movements WHERE tenant_id = @id AND (device_id IS NULL OR user_id IS NULL OR unit_id IS NULL OR document_id IS NULL)",
            ids.TenantId)).ShouldBe(0);
        (await In(laptop, sp => sp.GetRequiredService<StockFreshnessHandler>().GetAsync())).UpdatedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task Stock_and_prices_of_each_service_are_the_same_on_every_till_and_on_the_portal()
    {
        var (a, code, ids) = await LinkedBusinessAsync("SV");
        var (item, pc) = await NewStockItemAsync(a, "500009");
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "sel");
        foreach (var till in new[] { a, b })
        {
            await In(till, sp => sp.GetRequiredService<Application.Licensing.StoreModulesHandler>()
                .SaveAsync(new Application.Licensing.SaveStoreModulesCommand(new Domain.Licensing.StoreModuleChoice(true, true, false, false, false))));
        }

        // One till gives it to the Carinderia, with a price of its own; the other one sells it there.
        await StockAsync(a, StockDocumentType.Delivery, item, pc, 24m, 30m);
        await In(a, sp => sp.GetRequiredService<ProductManagementHandler>().AddToAreaAsync(new AddToAreaCommand([item], BusinessArea.Carinderia)));
        await In(a, sp => sp.GetRequiredService<PriceManagementHandler>().SetPriceAsync(new SetPriceCommand(item, pc, 60m, Service: BusinessArea.Carinderia)));
        await In(a, sp => sp.GetRequiredService<InventoryHandler>().SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.ServiceTransfer, null, null, null, null,
            [new StockLineInput(item, pc, 10m)], true, Area: BusinessArea.Store, ToArea: BusinessArea.Carinderia)));
        await SyncAllAsync(a, b);
        var dineIn = await In(b, async sp =>
        {
            await sp.GetRequiredService<ShiftHandler>().OpenAsync(new OpenShiftCommand(1000m));
            var sale = await sp.GetRequiredService<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(
                new CartInput(PriceMode.Auto, [new CartLineInput(item, pc, 2m)], OrderType: OrderType.DineIn), [new TenderInput("CASH", 120m)]));
            return sale.SaleId;
        });
        await SellOneItemAsync(b, item, pc, 1m);
        var wrong = await In(b, async sp => (await sp.GetRequiredService<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(
            new CartInput(PriceMode.Auto, [new CartLineInput(item, pc, 1m)], OrderType: OrderType.TakeOut), [new TenderInput("CASH", 60m)]))).SaleId);
        await In(b, sp => sp.GetRequiredService<CheckoutHandler>().VoidAsync(new VoidSaleCommand(wrong, "Wrong item")));
        await SyncAllAsync(a, b);
        await In(b, sp => sp.GetRequiredService<ReturnHandler>().ReturnAsync(new ReturnSaleCommand(dineIn, [new ReturnLineInput(1, 1m)], "CASH", "Not opened")));
        await SyncAllAsync(a, b);
        await ShouldAgreeAsync(ids.BranchId, a, b);
        (await StockByServiceAsync(a))[(item, BusinessArea.Store)].OnHand.ShouldBe(13m);
        (await StockByServiceAsync(a))[(item, BusinessArea.Carinderia)].OnHand.ShouldBe(9m);

        // The owner sends some back on the portal and changes the Store's price only.
        await PortalAsync(ids.TenantId, async (sp, actor) =>
        {
            var stock = sp.GetRequiredService<Application.Portal.PortalStockHandler>();
            (await stock.ItemAsync(actor, ids.BranchId, item, BusinessArea.Carinderia)).Item.OnHand.ShouldBe(9m);
            var line = (await stock.ItemAsync(actor, ids.BranchId, item, BusinessArea.Carinderia)).Item;
            await stock.MoveAsync(actor, new Application.Portal.PortalServiceMove(Guid.CreateVersion7(), ids.BranchId, BusinessArea.Carinderia, BusinessArea.Store, null,
                [new Application.Portal.PortalTransferLine($"{line.Sku}", 3m)]));
            var catalog = sp.GetRequiredService<Application.Portal.PortalCatalogHandler>();
            var p = await catalog.GetAsync(actor, item, BusinessArea.Store);
            await catalog.SaveAsync(actor, new Application.Portal.PortalProductSave(item, p.RowVersion, p.Name, p.ReceiptName, p.CategoryId, p.IsActive,
                p.Prices.ToDictionary(c => $"{c.PriceListId}:{c.UnitId}", c => c.StoreId is null ? 52m : c.Amount), Service: BusinessArea.Store));
            return true;
        });
        await SyncAllAsync(a, b);
        await ShouldAgreeAsync(ids.BranchId, a, b);
        foreach (var till in new[] { a, b })
        {
            (await StockByServiceAsync(till))[(item, BusinessArea.Store)].OnHand.ShouldBe(16m);
            async Task<decimal?> PriceIn(BusinessArea service) =>
                (await In(till, sp => sp.GetRequiredService<ProductLookup>().GetDetailsAsync(item, service: service))).Units.Single().Price;
            (await PriceIn(BusinessArea.Store), await PriceIn(BusinessArea.Carinderia)).ShouldBe((52m, 60m));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Three_tills_online_and_offline_in_any_order_end_with_the_same_stock(int seed)
    {
        var random = new Random(seed);
        var (a, code, ids) = await LinkedBusinessAsync("S3");
        var items = new List<(Guid Product, Guid Unit)>();
        for (var i = 0; i < 4; i++)
        {
            items.Add(await NewStockItemAsync(a, $"51000{i}"));
        }

        await SyncAllAsync(a);
        var tills = new[] { a, await JoinTillAsync(code, "MAIN", "ben"), await JoinTillAsync(code, "MAIN", "cat") };
        await SyncAllAsync(tills);
        for (var step = 0; step < 60; step++)
        {
            var till = tills[random.Next(3)];
            var (product, unit) = items[random.Next(items.Count)];
            switch (random.Next(8))
            {
                case 0 or 1:
                    await StockAsync(till, StockDocumentType.Delivery, product, unit, random.Next(1, 40), random.Next(100, 9000) / 100m);
                    break;
                case 2 or 3 or 4:
                    await SellOneItemAsync(till, product, unit, random.Next(1, 6));
                    break;
                case 5:
                    await StockAsync(till, StockDocumentType.Adjustment, product, unit, random.Next(1, 5));
                    break;
                case 6:
                    Internet(till, random.Next(2) == 0);
                    break;
                default:
                    await SyncOf(till).SyncNowAsync(); // may be offline
                    await ProcessInboxAsync();
                    break;
            }
        }

        foreach (var till in tills)
        {
            Internet(till, true);
            (await till.GetRequiredService<SyncPushService>().PushAsync(retryNow: true)).Error.ShouldBeNull();
        }

        await ProcessInboxAsync();
        await SyncAllAsync(tills);
        await ShouldAgreeAsync(ids.BranchId, tills);
    }

    [Fact]
    public async Task Tills_that_counted_separately_before_come_together()
    {
        // Both tills have movements the other never saw, uploaded before either downloaded any stock.
        var (a, code, ids) = await LinkedBusinessAsync("SB");
        var (item, pc) = await NewStockItemAsync(a, "520001");
        await StockAsync(a, StockDocumentType.Opening, item, pc, 100m, 10m);
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncOf(b).DownloadAsync();
        await SellOneItemAsync(b, item, pc, 7m);
        (await StockOfAsync(b))[item].OnHand.ShouldBe(-7m);

        await SyncAllAsync(a, b);

        await ShouldAgreeAsync(ids.BranchId, a, b);
        (await StockOfAsync(b))[item].OnHand.ShouldBe(93m);
    }

    [Fact]
    public async Task Quantity_prices_and_low_stock_levels_reach_the_other_till()
    {
        var (a, code, ids) = await LinkedBusinessAsync("SQ");
        var (item, pc) = await NewStockItemAsync(a, "530001");
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncAllAsync(a, b);

        await In(a, sp => sp.GetRequiredService<ProductSalesSetupHandler>().SetPriceBreaksAsync(new SetPriceBreaksCommand(item, pc, [new PriceBreakInput(12m, 45m)])));
        await In(a, sp => sp.GetRequiredService<InventoryHandler>().SetReorderLevelAsync(new SetReorderLevelCommand(item, 6m)));
        await SyncAllAsync(a, b);

        await In(b, async sp =>
        {
            var db = sp.GetRequiredService<LocalDbContext>();
            (await db.PriceBreaks.AsNoTracking().SingleAsync(p => p.ProductId == item)).Price!.Value.Amount.ShouldBe(45m);
            (await db.StockBalances.AsNoTracking().SingleAsync(x => x.ProductId == item)).ReorderLevel.Value.ShouldBe(6m);
        });

        // The last one the server received counts, on every till.
        await In(b, sp => sp.GetRequiredService<InventoryHandler>().SetReorderLevelAsync(new SetReorderLevelCommand(item, 9m)));
        await SyncAllAsync(b, a);
        foreach (var till in new[] { a, b })
        {
            (await In(till, sp => sp.GetRequiredService<LocalDbContext>().StockBalances.AsNoTracking().SingleAsync(x => x.ProductId == item))).ReorderLevel.Value.ShouldBe(9m);
        }

        (await CountAsync("SELECT COUNT(*) FROM sync.sync_inbox WHERE tenant_id = @id AND processing_status <> 'processed'", ids.TenantId)).ShouldBe(0);
    }

    [Fact]
    public async Task Another_business_and_a_blocked_till_get_nothing()
    {
        var (a, code, ids) = await LinkedBusinessAsync("SX");
        var (item, pc) = await NewStockItemAsync(a, "540001");
        await StockAsync(a, StockDocumentType.Delivery, item, pc, 5m, 1m);
        await SyncAllAsync(a);
        var (other, _, _) = await LinkedBusinessAsync("SY");
        (await other.GetRequiredService<ICloudStockApi>().PullAsync(0, 500)).Movements.ShouldBeEmpty();
        (await other.GetRequiredService<ICloudStockApi>().TotalsAsync()).Totals.ShouldBeEmpty();
        (await other.GetRequiredService<ICloudStockApi>().TillsAsync()).Tills.ShouldBeEmpty();

        var b = await JoinTillAsync(code, "MAIN", "ben");
        (await b.GetRequiredService<ICloudStockApi>().PullAsync(0, 500)).Movements.Count.ShouldBe(1);
        await BlockAsync((await In(b, sp => sp.GetRequiredService<LocalDbContext>().Devices.AsNoTracking().OrderByDescending(d => d.CreatedAt).FirstAsync())).Id);
        foreach (var ask in new Func<ICloudStockApi, Task>[] { x => x.PullAsync(0, 500), x => x.TotalsAsync(), x => x.TillsAsync(), x => x.WaitForChangesAsync(null) })
        {
            (await Should.ThrowAsync<CloudRequestException>(() => ask(b.GetRequiredService<ICloudStockApi>()))).StatusCode.ShouldBe(401);
        }
    }

    [Fact]
    public async Task A_sale_reaches_the_other_till_within_seconds_by_itself_and_after_an_outage()
    {
        var (a, code, ids) = await LinkedBusinessAsync("SL");
        var (item, pc) = await NewStockItemAsync(a, "550001");
        await StockAsync(a, StockDocumentType.Delivery, item, pc, 50m, 10m);
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncAllAsync(a, b);

        using var stop = new CancellationTokenSource();
        var server = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await ProcessInboxAsync();
                await Task.Delay(50);
            }
        });
        try
        {
            a.GetRequiredService<LiveSync>().Start();
            b.GetRequiredService<LiveSync>().Start();
            await Task.Delay(1500);

            var watch = Stopwatch.StartNew();
            await SellOneItemAsync(a, item, pc, 1m);
            await UntilAsync(async () => (await StockOfAsync(b))[item].OnHand == 49m);
            watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(8));

            // B loses the internet and both go on selling.
            Internet(b, false);
            await SellOneItemAsync(b, item, pc, 2m);
            await SellOneItemAsync(a, item, pc, 3m);
            await Task.Delay(1000);
            (await StockOfAsync(b))[item].OnHand.ShouldBe(47m);
            Internet(b, true);
            await UntilAsync(async () => (await StockOfAsync(a))[item].OnHand == 44m && (await StockOfAsync(b))[item].OnHand == 44m);
            await ShouldAgreeAsync(ids.BranchId, a, b);
        }
        finally
        {
            await a.GetRequiredService<LiveSync>().DisposeAsync();
            await b.GetRequiredService<LiveSync>().DisposeAsync();
            await stop.CancelAsync();
            await server;
        }
    }

    [Fact]
    public async Task A_wrong_stock_number_is_found_and_put_right_by_the_daily_check()
    {
        var (a, code, ids) = await LinkedBusinessAsync("SC");
        var (item, pc) = await NewStockItemAsync(a, "560001");
        await StockAsync(a, StockDocumentType.Delivery, item, pc, 20m, 10m);
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncAllAsync(a, b);
        await In(b, async sp =>
        {
            var db = sp.GetRequiredService<LocalDbContext>();
            await db.Database.ExecuteSqlRawAsync("UPDATE stock_balances SET on_hand = 170000");
            await db.Database.ExecuteSqlRawAsync("DELETE FROM app_settings WHERE key = 'sync.stock_checked_at'");
        });

        await SyncAllAsync(a, b);

        await ShouldAgreeAsync(ids.BranchId, a, b);
    }

    [Fact]
    public async Task A_count_warns_about_a_till_that_is_away()
    {
        var (a, code, _) = await LinkedBusinessAsync("SW");
        await SyncAllAsync(a);
        (await In(a, sp => sp.GetRequiredService<StockFreshnessHandler>().BeforeCountAsync())).ShouldBeEmpty();
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncAllAsync(b, a);
        (await In(a, sp => sp.GetRequiredService<StockFreshnessHandler>().BeforeCountAsync())).ShouldBeEmpty();

        await using (var all = new Infrastructure.Postgres.Persistence.CloudDbContext(UniversalPOS.TestSupport.CloudTestDatabase.CloudOptions(factory.ConnectionString)))
        {
            await all.Database.ExecuteSqlRawAsync("UPDATE identity.devices SET last_seen_at = now() - interval '1 hour' WHERE device_name = 'Till ben'");
        }

        (await In(a, sp => sp.GetRequiredService<StockFreshnessHandler>().BeforeCountAsync())).Single().ShouldContain("Till ben is not online");
        Internet(a, false);
        (await In(a, sp => sp.GetRequiredService<StockFreshnessHandler>().BeforeCountAsync())).Single().ShouldContain("offline");
    }

    private static async Task UntilAsync(Func<Task<bool>> done)
    {
        for (var i = 0; i < 300; i++)
        {
            if (await done())
            {
                return;
            }

            await Task.Delay(100);
        }

        (await done()).ShouldBeTrue("it did not arrive within 30 seconds");
    }
}

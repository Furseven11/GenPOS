using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sales;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Sync;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>Stock of the store's other tills on this device (docs/SPRINT-20.md), with the real encrypted database.</summary>
[Collection(SpeedCollection.Name)]
public sealed class SharedStockPersistenceTests : IAsyncLifetime
{
    private static readonly Guid OtherTill = Guid.CreateVersion7();
    private LocalDatabase _db = null!;
    private Guid _tenant;
    private Guid _branch;
    private Guid _pc;
    private Guid _vat;

    public async Task InitializeAsync()
    {
        _db = await LocalDatabase.CreateAsync();
        var business = await _db.CreateBusinessAsync();
        (_tenant, _branch) = (business.TenantId, business.BranchId);
        await InAsync(async sp =>
        {
            await sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin);
            await TestShift.EnsureOpenAsync(sp);
            return 0;
        });
        _pc = await _db.WithDbAsync(db => db.Units.Where(u => u.Code == "PC").Select(u => u.Id).SingleAsync());
        _vat = await _db.WithDbAsync(db => db.TaxCategories.Where(t => t.Code == "VAT").Select(t => t.Id).SingleAsync());
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        LocalDatabase.DeleteDirectory(_db.Directory);
    }

    private async Task<T> InAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = _db.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private Task<Guid> ItemAsync(string sku) => InAsync(sp => sp.GetRequiredService<ProductManagementHandler>().CreateAsync(
        new CreateProductCommand(sku, "Item " + sku, null, ProductType.Stock, _pc, _vat, null, null, false, null, 10m)));

    private static StockMovementDto Movement(Guid product, decimal delta, decimal cost = 5m, string type = "Receipt", Guid? unit = null) =>
        new(1, Guid.CreateVersion7(), product, OtherTill, OtherTill, type, delta, unit, unit is null ? null : delta, cost, Guid.CreateVersion7(), null, null, DateTimeOffset.UtcNow);

    private Task<int> ApplyAsync(params StockMovementDto[] movements) => ApplyAsync(movements, []);

    private Task<int> ApplyAsync(StockMovementDto[] movements, StockLevelDto[] levels) => InAsync(async sp =>
    {
        var added = 0;
        await sp.GetRequiredService<IUnitOfWork>().ExecuteLowAsync(async ct =>
            added = await sp.GetRequiredService<SharedStockApplier>().ApplyAsync(_tenant, _branch, movements, [], levels, ct));
        return added;
    });

    private Task<StockBalance?> BalanceAsync(Guid product) => _db.WithDbAsync(db => db.StockBalances.AsNoTracking().SingleOrDefaultAsync(b => b.ProductId == product));

    [Fact]
    public async Task A_change_counts_once_keeps_its_till_and_is_not_uploaded_again()
    {
        var item = await ItemAsync("A1");
        var outbox = await _db.WithDbAsync(db => db.SyncOutbox.CountAsync());
        var delivery = Movement(item, 10m);
        (await ApplyAsync(delivery, delivery)).ShouldBe(1);
        (await ApplyAsync(delivery)).ShouldBe(0);

        (await BalanceAsync(item))!.OnHand.Value.ShouldBe(10m);
        var saved = await _db.WithDbAsync(db => db.StockMovements.AsNoTracking().SingleAsync());
        saved.DeviceId.ShouldBe(OtherTill);
        saved.UnitId.ShouldBe(_pc); // the upload did not say: the base unit
        (await _db.WithDbAsync(db => db.SyncOutbox.CountAsync())).ShouldBe(outbox);
    }

    [Fact]
    public async Task A_change_waits_for_its_product_and_for_an_app_that_knows_it()
    {
        var unknown = Guid.CreateVersion7();
        var item = await ItemAsync("A2");
        await ApplyAsync([Movement(unknown, 3m), Movement(item, 1m, type: "SomethingNew")], [new StockLevelDto(unknown, 4m)]);
        (await InAsync(sp => sp.GetRequiredService<ISharedStockStore>().CountWaitingAsync())).ShouldBe(3);
        (await BalanceAsync(item)).ShouldBeNull();

        // The product arrives with the next download.
        await InAsync(async sp =>
        {
            await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(ct =>
            {
                sp.GetRequiredService<LocalDbContext>().Products.Add(new Product(unknown, _tenant, "LATE", "Late item", null, ProductType.Stock, _pc, _vat, null, null, false, DateTimeOffset.UtcNow));
                return Task.CompletedTask;
            });
            return 0;
        });
        var ready = await InAsync(sp => sp.GetRequiredService<ISharedStockStore>().WaitingAsync(500));
        await ApplyAsync([.. ready.Where(r => r.Movement is not null).Select(r => r.Movement!)], [.. ready.Where(r => r.Level is not null).Select(r => r.Level!)]);
        var late = (await BalanceAsync(unknown))!;
        (late.OnHand.Value, late.ReorderLevel.Value).ShouldBe((3m, 4m));
        (await InAsync(sp => sp.GetRequiredService<ISharedStockStore>().CountWaitingAsync())).ShouldBe(1); // still the one this version doesn't know
    }

    [Fact]
    public async Task Sales_and_deliveries_go_first_while_a_long_download_is_saved()
    {
        var items = new List<Guid>();
        for (var i = 0; i < 40; i++)
        {
            items.Add(await ItemAsync($"L{i:00}"));
        }

        await InAsync(async sp => await SellAsync(sp, items[0])); // warm up
        using var stop = new CancellationTokenSource();
        var steps = 0;
        var download = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await ApplyAsync(Enumerable.Range(0, 50).Select(i => Movement(items[i % items.Count], 1m)).ToArray());
                steps++;
            }
        });
        var waits = new List<double>();
        for (var i = 0; i < 40; i++)
        {
            var watch = Stopwatch.StartNew();
            await InAsync(sp => i % 4 == 3 ? DeliverAsync(sp, items[i]) : SellAsync(sp, items[i]));
            waits.Add(watch.Elapsed.TotalMilliseconds);
        }

        await stop.CancelAsync();
        await download;
        steps.ShouldBeGreaterThan(5); // it really ran at the same time
        waits.Max().ShouldBeLessThan(2000, $"longest of {waits.Count}: {waits.Max():0} ms, median {waits.Order().ElementAt(20):0} ms, {steps} steps");
        await InAsync(async sp =>
        {
            (await sp.GetRequiredService<SharedStockApplier>().RebuildAsync(_branch)).ShouldBe(0); // every balance equals its ledger
            return 0;
        });
    }

    private Task<Guid> SellAsync(IServiceProvider sp, Guid item) => Id(sp.GetRequiredService<CheckoutHandler>().CompleteAsync(
        new CompleteSaleCommand(new CartInput(PriceMode.Auto, [new CartLineInput(item, _pc, 1)]), [new TenderInput("CASH", 100)])));

    private Task<Guid> DeliverAsync(IServiceProvider sp, Guid item) => Id(sp.GetRequiredService<InventoryHandler>().SaveAsync(
        new EditStockDocumentCommand(null, StockDocumentType.Delivery, null, null, null, null, [new StockLineInput(item, _pc, 2m, 4m)], true)));

    private static async Task<Guid> Id(Task work)
    {
        await work;
        return Guid.Empty;
    }
}

/// <summary>People at the till go before downloads.</summary>
public sealed class WriteGateTests
{
    [Fact]
    public async Task People_go_before_downloads_and_everyone_gets_a_turn()
    {
        var gate = new WriteGate();
        var order = new List<string>();
        var first = await gate.EnterAsync(low: true, default);
        var waiting = new[] { ("download 1", true), ("sale 1", false), ("download 2", true), ("sale 2", false) }.Select(x => TakeAsync(x.Item1, x.Item2)).ToList();
        first.Dispose();
        await Task.WhenAll(waiting);
        order.ShouldBe(["sale 1", "sale 2", "download 1", "download 2"]);

        async Task TakeAsync(string name, bool low)
        {
            using var pass = await gate.EnterAsync(low, default);
            order.Add(name);
            await Task.Yield();
        }
    }

    [Fact]
    public async Task Someone_who_gives_up_does_not_hold_the_others()
    {
        var gate = new WriteGate();
        var first = await gate.EnterAsync(low: false, default);
        using var stop = new CancellationTokenSource();
        var gone = gate.EnterAsync(low: false, stop.Token);
        var next = gate.EnterAsync(low: true, default);
        await stop.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => gone);
        first.Dispose();
        first.Dispose(); // twice changes nothing
        (await next.WaitAsync(TimeSpan.FromSeconds(5))).Dispose();
        (await gate.EnterAsync(low: true, default).WaitAsync(TimeSpan.FromSeconds(5))).Dispose();
    }
}

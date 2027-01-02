using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Api.Tests;

/// <summary>Expiration dates between the counters of a branch (docs/SPRINT-51.md): real devices, real API, real PostgreSQL.</summary>
public sealed partial class DeviceToCloudTests
{
    [Fact]
    public async Task An_expiration_date_reaches_the_other_till_and_what_is_taken_out_there_comes_back()
    {
        var (laptop, code, ids) = await LinkedBusinessAsync("EX");
        var (item, pc) = await NewStockItemAsync(laptop, "510001");
        await SyncAllAsync(laptop);
        var z108 = await JoinTillAsync(code, "MAIN", "zia");
        var soon = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10));
        var later = soon.AddDays(200);
        await In(laptop, sp => sp.GetRequiredService<InventoryHandler>().SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, null, null, null, null,
            [new StockLineInput(item, pc, 6, 10m, ExpiresOn: soon), new StockLineInput(item, pc, 10, 10m, ExpiresOn: later)], true)));
        await In(laptop, async sp => { await sp.GetRequiredService<ExpiryHandler>().SetWarnDaysAsync(new SetExpiryWarningCommand(45)); return 0; });
        await SyncAllAsync(laptop, z108);

        await SellOneItemAsync(laptop, item, pc, 2);
        await SyncAllAsync(laptop, z108);
        var list = await In(z108, sp => sp.GetRequiredService<ExpiryHandler>().SoonAsync());
        list.WarnDays.ShouldBe(45);
        var row = list.Rows.ShouldHaveSingleItem();
        (row.ExpiresOn, row.Left).ShouldBe((soon, 4m));

        // A date for stock that is already there, and one that has passed: asked about on both tills.
        await In(z108, async sp => { await sp.GetRequiredService<ExpiryHandler>().TakeOutAsync(new TakeOutExpiryCommand(row.Id, 3)); return 0; });
        await In(z108, async sp => { await sp.GetRequiredService<ExpiryHandler>().AddAsync(new AddExpiryCommand(item, 1, soon.AddDays(-20))); return 0; });
        await SyncAllAsync(z108, laptop);
        (await In(laptop, sp => sp.GetRequiredService<ExpiryHandler>().CheckSaleAsync(item))).ShouldNotBeNull().Left.ShouldBe(1m);
        await SellOneItemAsync(laptop, item, pc, 4); // the cashier looked at the date: these were good
        (await In(laptop, sp => sp.GetRequiredService<ExpiryHandler>().CheckSaleAsync(item))).ShouldNotBeNull().Left.ShouldBe(1m);
        await SyncAllAsync(laptop, z108);
        await ShouldAgreeAsync(ids.BranchId, laptop, z108);
        foreach (var till in new[] { laptop, z108 })
        {
            var all = await In(till, sp => sp.GetRequiredService<ExpiryHandler>().OfItemAsync(item));
            all.Rows.Select(r => (r.ExpiresOn, r.Left)).ShouldBe([(soon.AddDays(-20), 1m), (later, 6m)]);
            all.Undated.ShouldBe(0m);
            (await In(till, sp => sp.GetRequiredService<LocalDbContext>().StockExpiries.AsNoTracking().CountAsync(x => x.ClosedAt != null))).ShouldBe(1);
        }
    }

    [Fact]
    public async Task A_date_that_was_sold_out_is_forgotten_and_one_that_comes_before_its_product_waits()
    {
        var (laptop, code, ids) = await LinkedBusinessAsync("EY");
        var (item, pc) = await NewStockItemAsync(laptop, "510002");
        await StockAsync(laptop, StockDocumentType.Delivery, item, pc, 5m, 10m);
        var old = Guid.CreateVersion7();
        await In(laptop, async sp =>
        {
            var db = sp.GetRequiredService<LocalDbContext>();
            db.StockExpiries.Add(new StockExpiry(old, ids.TenantId, ids.BranchId, item, Domain.Catalog.BusinessArea.Store, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-60)),
                new Domain.Common.Quantity(3), null, null, DateTimeOffset.UtcNow.AddDays(-90)));
            return await db.SaveChangesAsync();
        });
        (await In(laptop, sp => sp.GetRequiredService<ExpiryHandler>().SoonAsync())).Rows.ShouldBeEmpty();
        (await In(laptop, sp => sp.GetRequiredService<LocalDbContext>().StockExpiries.AsNoTracking().SingleAsync())).UsedUp.ShouldBeTrue();

        // The stock list comes before the products only when a page breaks off; the same store method is used then.
        var unknown = new Contracts.Sync.StockExpiryDto(Guid.CreateVersion7(), Guid.CreateVersion7(), "Store", new DateOnly(2027, 5, 1), 2, null, null, DateTimeOffset.UtcNow, null);
        await In(laptop, async sp =>
        {
            await sp.GetRequiredService<Application.Abstractions.Persistence.IUnitOfWork>().ExecuteAsync(ct =>
                sp.GetRequiredService<Application.Sync.SharedStockApplier>().ApplyExpiriesAsync(ids.TenantId, ids.BranchId, [unknown], ct));
            return 0;
        });
        (await In(laptop, sp => sp.GetRequiredService<Application.Abstractions.Sync.ISharedStockStore>().CountWaitingAsync())).ShouldBe(1);
        (await In(laptop, sp => sp.GetRequiredService<LocalDbContext>().StockExpiries.AsNoTracking().CountAsync())).ShouldBe(1);
    }
}

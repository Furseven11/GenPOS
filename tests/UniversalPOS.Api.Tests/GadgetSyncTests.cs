using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Licensing;
using UniversalPOS.Domain.Sales;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Api.Tests;

/// <summary>Sprint 14: two counters of one store and a second store share serials, jobs and deposits through the real API and PostgreSQL.</summary>
public sealed partial class DeviceToCloudTests
{
    /// <summary>The two stores with "Computers and gadgets" on, and two graphics cards in the main store.</summary>
    private async Task<(TwoStores Stores, ServiceProvider Counter2, Guid Gpu, Guid Pc)> GadgetStoresAsync()
    {
        var s = await TwoStoresAsync();
        await EnableAsync(s.Main);
        await EnableAsync(s.Second);
        var (gpu, pc) = await In(s.Main, async sp =>
        {
            var db = sp.GetRequiredService<LocalDbContext>();
            var unit = await db.Units.Where(u => u.Code == "PC").Select(u => u.Id).SingleAsync();
            var vat = await db.TaxCategories.Where(t => t.Code == "VAT").Select(t => t.Id).SingleAsync();
            var products = sp.GetRequiredService<ProductManagementHandler>();
            var id = await products.CreateAsync(new CreateProductCommand("GPU", "RTX 4060", null, ProductType.Stock, unit, vat, null, null, false, null, 20000m));
            await products.SetGadgetAsync(new SetProductGadgetCommand(id, SerialTracking.Serial, "8 GB", 30, 12, WarrantyBy.Store));
            await sp.GetRequiredService<InventoryHandler>().SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, "PC Supplier", null, null, null,
                [new StockLineInput(id, unit, 2m, 15000m, Serials: ["GPU-001", "GPU-002"])], Post: true));
            return (id, unit);
        });
        await SyncAsync(s.Main);
        var counter = await JoinAsync(s.Code, "MAIN", "cara");
        await EnableAsync(counter);
        await SyncAsync(s.Second);
        return (s, counter, gpu, pc);
    }

    private static Task EnableAsync(ServiceProvider device) => In(device, async sp =>
    {
        await sp.GetRequiredService<StoreModulesHandler>().SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(true, false, false, false, Gadgets: true)));
        var shift = sp.GetRequiredService<Application.Cash.ShiftHandler>();
        await shift.OpenAsync(new Application.Cash.OpenShiftCommand(0m));
    });

    private static Task<CompleteSaleResult> SellUnitAsync(ServiceProvider device, Guid gpu, Guid pc, string serial) => In(device, sp =>
        sp.GetRequiredService<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(
            new CartInput(PriceMode.Auto, [new CartLineInput(gpu, pc, 1, Serials: [serial])]), [new TenderInput("CASH", 20000m)])));

    private static Task<SerialUnit> LocalUnitAsync(ServiceProvider device, string serial) =>
        In(device, sp => sp.GetRequiredService<LocalDbContext>().SerialUnits.AsNoTracking().SingleAsync(u => u.Serial == serial));

    [Fact]
    public async Task Counters_of_a_store_share_their_serials_and_one_sold_twice_is_flagged()
    {
        var (s, counter, gpu, pc) = await GadgetStoresAsync();
        (await In(counter, sp => sp.GetRequiredService<LocalDbContext>().Products.AsNoTracking().SingleAsync(p => p.Id == gpu))).SerialTracking.ShouldBe(SerialTracking.Serial);
        (await LocalUnitAsync(counter, "GPU-001")).State.ShouldBe(SerialState.InStock);

        // Both counters sell the same unit while neither has internet.
        var first = await SellUnitAsync(s.Main, gpu, pc, "GPU-001");
        await SellUnitAsync(counter, gpu, pc, "GPU-001");
        await SyncAsync(s.Main);
        await SyncAsync(counter);
        await SyncAsync(s.Main);
        (await LocalUnitAsync(s.Main, "GPU-001")).SoldTwice.ShouldBeTrue();
        (await LocalUnitAsync(counter, "GPU-001")).SoldTwice.ShouldBeTrue();

        // The other store does not download them, but finds the unit online.
        await SyncAsync(s.Second);
        (await In(s.Second, sp => sp.GetRequiredService<LocalDbContext>().SerialUnits.CountAsync())).ShouldBe(0);
        var online = (await In(s.Second, sp => sp.GetRequiredService<SerialHandler>().FindOnlineAsync("gpu-001"))).Single();
        (online.StoreName, online.ProductName).ShouldBe(("Main Store", "RTX 4060"));
        (await CountAsync("SELECT COUNT(*) FROM sync.sync_inbox WHERE tenant_id = @id AND processing_status <> 'processed'", s.TenantId)).ShouldBe(0);
        first.Number.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_serial_travels_with_its_transfer()
    {
        var (s, _, gpu, pc) = await GadgetStoresAsync();
        var sent = await In(s.Main, sp => sp.GetRequiredService<StockTransferHandler>()
            .SaveAsync(new EditStockTransferCommand(null, s.SecondId, null, [new TransferLineInput(gpu, pc, 1m, ["GPU-002"])], Send: true)));
        await SyncAsync(s.Main);
        await SyncAsync(s.Second);
        await ReceiveAsync(s.Second, sent.TransferId, 1m);
        (await LocalUnitAsync(s.Second, "GPU-002")).State.ShouldBe(SerialState.InStock);
        (await LocalUnitAsync(s.Main, "GPU-002")).State.ShouldNotBe(SerialState.InStock);
        await SellUnitAsync(s.Second, gpu, pc, "GPU-002");
    }

    [Fact]
    public async Task Jobs_and_deposits_reach_the_other_counter_and_packages_every_store()
    {
        var (s, counter, gpu, pc) = await GadgetStoresAsync();
        var reserved = await In(s.Main, sp => sp.GetRequiredService<ReservationHandler>().CreateAsync(new CreateReservationCommand(false, null, "Ana", null,
            [new AgreedLineInput(gpu, pc, 1m, Serials: ["GPU-001"])], null, null, new DepositInput(5000m, "CASH", 5000m))));
        var job = await In(s.Main, sp => sp.GetRequiredService<JobHandler>().OpenAsync(new OpenJobCommand(JobKind.Repair, "Ben", null, "Laptop", null, "Slow", null)));
        var package = await In(s.Main, sp => sp.GetRequiredService<QuotationHandler>().SaveAsync(new SaveQuotationCommand(null, true, "Starter PC", null, null, null, null, null,
            [new AgreedLineInput(gpu, pc, 1m)])));
        await SyncAsync(s.Main);
        await SyncAsync(counter);
        await SyncAsync(s.Second);

        // The other counter picks the reservation up and finishes the repair.
        (await LocalUnitAsync(counter, "GPU-001")).State.ShouldBe(SerialState.SetAside);
        var cart = await In(counter, sp => sp.GetRequiredService<ReservationHandler>().CartAsync(reserved.ReservationId));
        await In(counter, sp => sp.GetRequiredService<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(
            new CartInput(PriceMode.Auto, cart, ReservationId: reserved.ReservationId),
            [new TenderInput(PaymentMethodSetting.DepositCode, 5000m), new TenderInput("CASH", 15000m)])));
        await In(counter, sp => sp.GetRequiredService<JobHandler>().StepAsync(new JobStepCommand(job, JobEntryType.Ready)));
        await SyncAsync(counter);
        await SyncAsync(s.Main);
        (await In(s.Main, sp => sp.GetRequiredService<ReservationHandler>().GetAsync(reserved.ReservationId))).Row.Status.ShouldBe(ReservationStatus.PickedUp);
        (await In(s.Main, sp => sp.GetRequiredService<JobHandler>().GetAsync(job))).Row.Status.ShouldBe(JobStatus.Ready);

        (await In(s.Second, sp => sp.GetRequiredService<QuotationHandler>().ListAsync(packages: true))).Single().Id.ShouldBe(package);
        (await In(s.Second, sp => sp.GetRequiredService<LocalDbContext>().JobOrders.CountAsync())).ShouldBe(0);
        await Should.ThrowAsync<ValidationException>(() => In(s.Second, sp => sp.GetRequiredService<JobHandler>().GetAsync(job)));
    }
}

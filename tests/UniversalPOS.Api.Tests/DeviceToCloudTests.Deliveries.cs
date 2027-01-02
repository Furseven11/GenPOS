using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Portal;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Reports;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Api.Tests;

/// <summary>The Delivery report (docs/SPRINT-54.md): the same deliveries and the same "still to pay" on every counter and on the portal.</summary>
public sealed partial class DeviceToCloudTests
{
    private static Task<Guid> NewSupplierAsync(ServiceProvider device, string name) =>
        In(device, sp => sp.GetRequiredService<SupplierHandler>().AddAsync(new AddSupplierCommand(null, new SupplierInput(name, null, null, null, null, 30, null))));

    private static Task<Guid> ReceiveFromAsync(ServiceProvider device, Guid? supplier, string? name, string reference, params StockLineInput[] lines) => In(device, async sp =>
        (await sp.GetRequiredService<InventoryHandler>().SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, name, reference, null, null, lines, true, SupplierId: supplier))).DocumentId);

    private static Task<Guid> PayAsync(ServiceProvider device, Guid supplier, decimal amount) => In(device, async sp =>
        (await sp.GetRequiredService<SupplierHandler>().PayAsync(new PaySupplierCommand(supplier, amount, new SupplierPaymentInput("CASH", false, null), null),
            Application.Abstractions.Hardware.PaperWidth.Mm58)).Result.TransactionId);

    private static DateOnly LocalDay(int ahead) => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8).AddDays(ahead));

    private static async Task<IReadOnlyDictionary<Guid, (decimal Total, decimal? Owed)>> DeliveriesAsync(ServiceProvider device) =>
        (await In(device, sp => sp.GetRequiredService<DeliveryReportHandler>().ViewAsync(LocalDay(-3), LocalDay(1)))).Report.Rows.ToDictionary(r => r.Id, r => (r.Total, r.Owed));

    private async Task<IReadOnlyDictionary<Guid, (decimal Total, decimal? Owed)>> PortalDeliveriesAsync(Guid tenant) =>
        (await PortalAsync(tenant, (sp, actor) => sp.GetRequiredService<PortalDeliveriesHandler>().GetAsync(actor,
            new PortalDeliveryFilter(null, PortalPeriodKind.Today, LocalDay(-3), LocalDay(0), null, new DeliveryFilter())))).Report.Rows.ToDictionary(r => r.Id, r => (r.Total, r.Owed));

    [Fact]
    public async Task Deliveries_of_every_counter_and_the_portal_are_on_all_reports_with_what_is_still_to_pay()
    {
        var (a, code, ids) = await LinkedBusinessAsync("DL");
        var (item, pc) = await NewStockItemAsync(a, "540001");
        var agri = await NewSupplierAsync(a, "Agri Trading");

        // Not uploaded yet: the counter works it out alone.
        var first = await ReceiveFromAsync(a, agri, null, "DR 1", new StockLineInput(item, pc, 10, 100m));
        (await DeliveriesAsync(a))[first].ShouldBe((1000m, 1000m));
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "dina");
        await SyncAllAsync(a, b);

        var second = await ReceiveFromAsync(b, agri, null, "DR 2", new StockLineInput(item, pc, 5, 100m));
        var typed = await ReceiveFromAsync(b, null, "Market", "", new StockLineInput(item, pc, 1, 50m));
        await SyncAllAsync(b, a);
        var web = Guid.CreateVersion7();
        await PortalAsync(ids.TenantId, (sp, actor) => sp.GetRequiredService<PortalStockHandler>().ReceiveAsync(actor,
            new PortalDelivery(web, ids.BranchId, "Agri Trading", "DR 3", "Left at the back", [new PortalReceiveLine("540001", 2m, 100m)], PortalDeliveryPaid.NotYet)));
        await SyncAllAsync(a, b);

        async Task ShouldBeAsync(params (Guid Id, decimal Total, decimal? Owed)[] rows)
        {
            var expected = rows.ToDictionary(r => r.Id, r => (r.Total, r.Owed));
            (await PortalDeliveriesAsync(ids.TenantId)).ShouldBe(expected, ignoreOrder: true);
            (await DeliveriesAsync(a)).ShouldBe(expected, ignoreOrder: true);
            (await DeliveriesAsync(b)).ShouldBe(expected, ignoreOrder: true);
        }

        await ShouldBeAsync((first, 1000m, 1000m), (second, 500m, 500m), (typed, 50m, null), (web, 200m, 200m));

        // The oldest first, on whichever counter it is paid; before the upload the counter that paid knows it already.
        var paid = await PayAsync(b, agri, 1200m);
        (await DeliveriesAsync(b))[first].Owed.ShouldBe(0m);
        (await DeliveriesAsync(b))[second].Owed.ShouldBe(300m);
        (await DeliveriesAsync(a))[second].Owed.ShouldBe(500m);
        await SyncAllAsync(b, a);
        await ShouldBeAsync((first, 1000m, 0m), (second, 500m, 300m), (typed, 50m, null), (web, 200m, 200m));

        // Taken back: owed again. Then a delivery is cancelled: it leaves every report.
        await In(b, async sp => { await sp.GetRequiredService<SupplierHandler>().VoidPaymentAsync(new VoidSupplierPaymentCommand(paid, "Typed twice")); return 0; });
        (await DeliveriesAsync(b))[first].Owed.ShouldBe(1000m);
        await SyncAllAsync(b, a);
        await ShouldBeAsync((first, 1000m, 1000m), (second, 500m, 500m), (typed, 50m, null), (web, 200m, 200m));
        await PortalAsync(ids.TenantId, (sp, actor) => sp.GetRequiredService<PortalStockHandler>().CancelAsync(actor, web));
        await PortalAsync(ids.TenantId, (sp, actor) => sp.GetRequiredService<PortalPayablesHandler>().PayAsync(actor,
            new PortalSupplierPayment(Guid.CreateVersion7(), ids.BranchId, agri, 400m, null)));
        await SyncAllAsync(a, b);
        await ShouldBeAsync((first, 1000m, 600m), (second, 500m, 500m), (typed, 50m, null));

        // The rest of what is shown, and everything sent once more changes nothing.
        var row = (await In(a, sp => sp.GetRequiredService<DeliveryReportHandler>().ViewAsync(LocalDay(-3), LocalDay(1)))).Report.Rows.Single(r => r.Id == second);
        row.ShouldSatisfyAllConditions(r => r.Place.ShouldBe("Till dina"), r => r.Supplier.ShouldBe("Agri Trading"), r => r.Reference.ShouldBe("DR 2"), r => r.DueOn.ShouldNotBeNull(),
            r => (r.Lines.Single().Name, r.Lines.Single().Quantity, r.Lines.Single().Total).ShouldBe(("Item 540001", 5m, 500m)));
        await In(a, sp => sp.GetRequiredService<Application.Abstractions.Persistence.IUnitOfWork>()
            .ExecuteAsync(ct => sp.GetRequiredService<Application.Abstractions.Sync.ISharedStockStore>().SetCursorAsync("stock", 0, DateTimeOffset.UtcNow, ct)));
        await SyncAllAsync(a);
        await ShouldBeAsync((first, 1000m, 600m), (second, 500m, 500m), (typed, 50m, null));
        (await In(a, sp => sp.GetRequiredService<LocalDbContext>().BranchDeliveries.AsNoTracking().CountAsync())).ShouldBe(4);
        await ShouldAgreeAsync(ids.BranchId, a, b);
    }

    [Fact]
    public async Task A_delivery_cancelled_on_its_counter_leaves_the_reports_and_another_business_sees_none_of_it()
    {
        var (a, _, ids) = await LinkedBusinessAsync("DM");
        var (item, pc) = await NewStockItemAsync(a, "540002");
        var agri = await NewSupplierAsync(a, "Agri Trading");
        var first = await ReceiveFromAsync(a, agri, null, "DR 1", new StockLineInput(item, pc, 1, 100m));
        var second = await ReceiveFromAsync(a, agri, null, "DR 2", new StockLineInput(item, pc, 2, 100m));
        await PayAsync(a, agri, 150m);
        await SyncAllAsync(a);
        (await PortalDeliveriesAsync(ids.TenantId)).ShouldBe(new Dictionary<Guid, (decimal, decimal?)> { [first] = (100m, 0m), [second] = (200m, 150m) }, ignoreOrder: true);

        await In(a, async sp => { await sp.GetRequiredService<InventoryHandler>().ReverseAsync(new ReverseStockDocumentCommand(second)); return 0; });
        (await DeliveriesAsync(a)).Keys.ShouldBe([first]);
        await SyncAllAsync(a);
        (await DeliveriesAsync(a)).ShouldBe(await PortalDeliveriesAsync(ids.TenantId), ignoreOrder: true);
        (await DeliveriesAsync(a))[first].Owed.ShouldBe(0m);
        (await PortalAsync(ids.TenantId, (sp, actor) => sp.GetRequiredService<PortalDeliveriesHandler>().FindAsync(actor, second))).Cancelled.ShouldNotBeNull();

        // The update of a server that has these uploads already finds the same deliveries in them (this class has a database of its own).
        await PortalAsync(ids.TenantId, (sp, actor) => sp.GetRequiredService<PortalStockHandler>().ReceiveAsync(actor,
            new PortalDelivery(Guid.CreateVersion7(), ids.BranchId, "Agri Trading", "DR 3", null, [new PortalReceiveLine("540002", 2m, 100m)], PortalDeliveryPaid.Partly, 60m)));
        await ReceiveFromAsync(a, null, "Market", "", new StockLineInput(item, pc, 1, 50m));
        await SyncAllAsync(a);
        async Task<List<string>> FiledAsync()
        {
            await using var all = new Infrastructure.Postgres.Persistence.CloudDbContext(UniversalPOS.TestSupport.CloudTestDatabase.CloudOptions(factory.ConnectionString));
            return (await all.Deliveries.AsNoTracking().OrderBy(d => d.Id).ToListAsync()).ConvertAll(d =>
                $"{d.Id} {d.TenantId} {d.BranchId} {d.DeviceId} {d.Number} {d.Supplier} {(d.CancelledAt is null ? d.SupplierId : null)} {d.Reference} {d.Area} {d.ReceivedAt:O} {d.CancelledAt is not null} {d.Total:0.00} {d.Items} {d.Owed:0.00} {(d.CancelledAt is null ? d.DueDate : null)}");
        }

        var filed = await FiledAsync();
        await using (var migrate = new Infrastructure.Postgres.Persistence.CloudDbContext(UniversalPOS.TestSupport.CloudTestDatabase.CloudOptions(factory.Database.As("tm_migrate"))))
        {
            var names = migrate.Database.GetMigrations().ToList();
            await migrate.Database.MigrateAsync(names[names.FindIndex(n => n.EndsWith("_S54_Deliveries", StringComparison.Ordinal)) - 1]);
            await migrate.Database.ExecuteSqlRawAsync("UPDATE reporting.supplier_ledger SET document_id = NULL, reversal_of_id = NULL WHERE posted_by IS NULL"); // as it was kept before
            await migrate.Database.MigrateAsync();
        }

        await factory.Database.ApplyRolesAsync();
        (await FiledAsync()).ShouldBe(filed);
        filed.Count.ShouldBeGreaterThanOrEqualTo(4);

        var (_, _, other) = await LinkedBusinessAsync("DN");
        (await PortalDeliveriesAsync(other.TenantId)).ShouldBeEmpty();
        await Should.ThrowAsync<PortalNotFoundException>(() => PortalAsync(other.TenantId, (sp, actor) => sp.GetRequiredService<PortalDeliveriesHandler>().FindAsync(actor, first)));
    }
}

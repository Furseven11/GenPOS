using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Reports;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Licensing;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>The Delivery report on a counter that was never linked to the cloud (docs/SPRINT-54.md); with the server: DeviceToCloudTests.Deliveries.</summary>
public sealed class DeliveryReportPersistenceTests : IAsyncLifetime
{
    private LocalDatabase _db = null!;
    private Guid _piece;
    private Guid _vat;

    public async Task InitializeAsync()
    {
        _db = await LocalDatabase.CreateAsync();
        await _db.CreateBusinessAsync();
        await InScopeAsync(sp => sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin));
        _piece = await _db.WithDbAsync(db => db.Units.Where(u => u.Code == "PC").Select(u => u.Id).SingleAsync());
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

    private Task<Guid> ProductAsync(string sku, BusinessArea areas) => InScopeAsync(sp => sp.GetRequiredService<ProductManagementHandler>()
        .CreateAsync(new CreateProductCommand(sku, sku, null, ProductType.Stock, _piece, _vat, null, null, false, null, 20, Areas: areas)));

    private Task<Guid> ReceiveAsync(Guid product, decimal quantity, decimal cost, Guid? supplier, BusinessArea area, DateOnly? expires = null) => InScopeAsync(async sp =>
        (await sp.GetRequiredService<InventoryHandler>().SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, null, null, null, null,
            [new StockLineInput(product, _piece, quantity, cost, ExpiresOn: expires)], true, SupplierId: supplier, Area: area))).DocumentId);

    private Task<DeliveryReportView> ReportAsync(BusinessArea? area = null) => InScopeAsync(async sp =>
    {
        var (today, _) = await sp.GetRequiredService<ReportsHandler>().ResolveAsync(ReportPeriod.Today);
        return await sp.GetRequiredService<DeliveryReportHandler>().ViewAsync(today, today, area);
    });

    [Fact]
    public async Task A_counter_without_the_cloud_shows_its_deliveries_by_service_and_what_is_still_to_pay()
    {
        await InScopeAsync(async sp => { await sp.GetRequiredService<StoreModulesHandler>().SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(true, true, false, false, false))); return 0; });
        var (rice, pork) = (await ProductAsync("RICE", BusinessArea.Store), await ProductAsync("PORK", BusinessArea.Carinderia));
        var supplier = await InScopeAsync(sp => sp.GetRequiredService<SupplierHandler>().AddAsync(new AddSupplierCommand(null, new SupplierInput("Agri", null, null, null, null, 30, null))));
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(90));
        var first = await ReceiveAsync(rice, 10, 50, supplier, BusinessArea.Store, day);
        var second = await ReceiveAsync(pork, 2, 300, supplier, BusinessArea.Carinderia);
        await InScopeAsync(async sp => (await sp.GetRequiredService<SupplierHandler>()
            .PayAsync(new PaySupplierCommand(supplier, 700, new SupplierPaymentInput("CASH", false, null), null), PaperWidth.Mm58)).Result.Number);

        var all = (await ReportAsync()).Report;
        all.Rows.Select(r => r.Id).ShouldBe([second, first]);
        all.Rows.Select(r => (r.Total, r.StillToPay, r.Paid)).ShouldBe([(600m, 400m, DeliveryPaid.Partly), (500m, 0m, DeliveryPaid.Paid)]);
        var store = await ReportAsync(BusinessArea.Store);
        var line = store.Report.Rows.ShouldHaveSingleItem().Lines.ShouldHaveSingleItem();
        (line.Name, line.Quantity, line.UnitCost, line.ExpiresOn).ShouldBe(("RICE", 10m, 50m, day));
        (await ReportAsync(BusinessArea.Carinderia)).Report.Rows.Single().Id.ShouldBe(second); // the payment cleared the Store's first: it is one account

        // On paper and in the file.
        var paper = string.Join('\n', ReceiptBuilder.ToText(DeliveryReportHandler.ToReceipt(all.Rows[0], costs: true, PaperWidth.Mm58)));
        paper.ShouldContain("PORK");
        paper.ShouldContain("400.00");
        string.Join('\n', ReceiptBuilder.ToText(DeliveryReportHandler.ToReceipt(store, store.Report, "Delivery report", PaperWidth.Mm58))).ShouldContain("500.00");
        var file = await InScopeAsync(sp => sp.GetRequiredService<DeliveryReportHandler>().ExportAsync(store.From, store.To, new DeliveryFilter()));
        (file.Count, file.Content.Contains("PORK", StringComparison.Ordinal)).ShouldBe((2, true));

        // Cancelled: gone, and its part of the payment goes to the next one.
        await InScopeAsync(sp => sp.GetRequiredService<InventoryHandler>().ReverseAsync(new ReverseStockDocumentCommand(first)));
        (await ReportAsync()).Report.Rows.ShouldHaveSingleItem().StillToPay.ShouldBe(0m);
    }
}

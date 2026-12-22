using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Gadgets;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Application.Reports;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Gadgets;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Licensing;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>Sprint 14 on the real database: every record is written, read back in a new scope and shown in its report.</summary>
public sealed class GadgetPersistenceTests : IAsyncLifetime
{
    private LocalDatabase _db = null!;
    private Guid _pc;
    private Guid _gpu;
    private Guid _ram;

    public async Task InitializeAsync()
    {
        _db = await LocalDatabase.CreateAsync();
        await _db.CreateBusinessAsync();
        await DoAsync<SignInHandler>(h => h.SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin));
        await InScopeAsync(async sp =>
        {
            await TestShift.EnsureOpenAsync(sp);
            return 0;
        });
        await DoAsync<StoreModulesHandler>(h => h.SaveAsync(new SaveStoreModulesCommand(new StoreModuleChoice(true, false, false, false, Gadgets: true))));
        _pc = await _db.WithDbAsync(db => db.Units.Where(u => u.Code == "PC").Select(u => u.Id).SingleAsync());
        _gpu = await ProductAsync("GPU", "RTX 4060", 20000m, SerialTracking.Serial);
        _ram = await ProductAsync("RAM", "8GB DDR5", 1000m, SerialTracking.None);
        await DoAsync<InventoryHandler>(h => h.SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, "PC Supplier", null, null, null,
            [new StockLineInput(_gpu, _pc, 4m, 15000m, Serials: ["G1", "G2", "G3"]), new StockLineInput(_ram, _pc, 10m, 700m)], Post: true)));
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

    private Task<T> InAsync<THandler, T>(Func<THandler, Task<T>> action) where THandler : notnull =>
        InScopeAsync(sp => action(sp.GetRequiredService<THandler>()));

    private Task DoAsync<THandler>(Func<THandler, Task> action) where THandler : notnull => InScopeAsync(async sp =>
    {
        await action(sp.GetRequiredService<THandler>());
        return 0;
    });

    private async Task<Guid> ProductAsync(string sku, string name, decimal price, SerialTracking serials)
    {
        var vat = await _db.WithDbAsync(db => db.TaxCategories.Where(t => t.Code == DefaultTaxCategories.Vat).Select(t => t.Id).SingleAsync());
        var id = await InAsync((ProductManagementHandler h) => h.CreateAsync(new CreateProductCommand(sku, name, null, ProductType.Stock, _pc, vat, null, null, false,
            null, price)));
        await DoAsync<ProductManagementHandler>(h => h.SetGadgetAsync(new SetProductGadgetCommand(id, serials, "Specs of " + name, 30, 12, WarrantyBy.Supplier)));
        return id;
    }

    private Task<CompleteSaleResult> SellAsync(CartInput cart, params TenderInput[] tenders) =>
        InAsync((CheckoutHandler h) => h.CompleteAsync(new CompleteSaleCommand(cart, tenders)));

    private async Task<ReportTable> ReportAsync(ReportKind kind)
    {
        var today = await InAsync((ReportsHandler h) => h.ResolveAsync(ReportPeriod.Today));
        return await InAsync((ReportsHandler h) => h.RunAsync(kind, today.From, today.To));
    }

    [Fact]
    public async Task A_quotation_becomes_a_reservation_and_then_an_installment_sale()
    {
        var product = await _db.WithDbAsync(db => db.Products.AsNoTracking().SingleAsync(p => p.Id == _gpu));
        (product.SerialTracking, product.Specs, product.Warranty!.By).ShouldBe((SerialTracking.Serial, "Specs of RTX 4060", WarrantyBy.Supplier));

        var quote = await InAsync((QuotationHandler h) => h.SaveAsync(new SaveQuotationCommand(null, false, "Gaming 100% PC", null, "Ana Cruz", "0917", null, null,
            [new AgreedLineInput(_gpu, _pc, 1m, Slot: "GPU"), new AgreedLineInput(_ram, _pc, 2m)])));
        (await InAsync((QuotationHandler h) => h.ListAsync(false, "100%"))).Single().Total.ShouldBe(22000m);
        (await InAsync((QuotationHandler h) => h.ListAsync(false, "10_%"))).ShouldBeEmpty();

        var reserved = await InAsync((ReservationHandler h) => h.CreateAsync(new CreateReservationCommand(false, null, "Ana Cruz", "0917",
            [new AgreedLineInput(_gpu, _pc, 1m, Serials: ["G1"]), new AgreedLineInput(_ram, _pc, 2m)], null, null, new DepositInput(2000m, "CASH", 2000m), quote)));
        (await InAsync((SerialHandler h) => h.FindAsync("G1"))).Single().State.ShouldBe(SerialState.SetAside);
        (await _db.WithDbAsync(db => db.CashMovements.CountAsync(m => m.DocumentId == reserved.ReservationId || m.DocumentId == reserved.EntryId))).ShouldBe(1);

        var cart = new CartInput(PriceMode.Auto, await InAsync((ReservationHandler h) => h.CartAsync(reserved.ReservationId)), ReservationId: reserved.ReservationId);
        var sale = await SellAsync(cart, new TenderInput(PaymentMethodSetting.DepositCode, 2000m),
            new TenderInput(PaymentMethodSetting.InstallmentCode, 20000m, Installment: new InstallmentInput("BPI", 6, "OK1")));

        (await InAsync((ReservationHandler h) => h.GetAsync(reserved.ReservationId))).SaleNumber.ShouldBe(sale.Number);
        var owed = await InAsync((InstallmentHandler h) => h.ListAsync());
        (owed.Owed, owed.Lenders.Single().Lender).ShouldBe((20000m, "BPI"));
        await DoAsync<InstallmentHandler>(h => h.RecordPaidAsync(new LenderPaidCommand(owed.Rows[0].Id, 5000m, 100m, "R1", null)));
        (await InAsync((InstallmentHandler h) => h.ListAsync())).Owed.ShouldBe(15000m);
        var line = (await _db.WithDbAsync(db => db.Sales.AsNoTracking().SingleAsync(s => s.Id == sale.SaleId))).Lines.Single(l => l.ProductId == _gpu);
        line.Serials.ShouldBe(["G1"]);
        line.Warranty.ShouldNotBeNull();
        (await InAsync((SerialHandler h) => h.ListAsync("ana"))).Single().Serial.ShouldBe("G1");
    }

    [Fact]
    public async Task A_claim_with_a_swap_and_the_reports_are_kept()
    {
        var owner = await _db.WithDbAsync(db => db.Users.Select(u => u.Id).FirstAsync());
        var sale = await SellAsync(new CartInput(PriceMode.Auto, [new CartLineInput(_gpu, _pc, 1, Serials: ["G2"]), new CartLineInput(_gpu, _pc, 1, Serials: ["ODD-1"])],
            SalespersonId: owner), new TenderInput("CASH", 40000m));
        var job = await InAsync((JobHandler h) => h.OpenAsync(new OpenJobCommand(JobKind.Claim, "Ben", null, "RTX 4060", "G2", "No display", null, SaleNumber: sale.Number)));
        await DoAsync<JobHandler>(h => h.SwapAsync(new SwapUnitCommand(job, "G3")));
        await DoAsync<JobHandler>(h => h.SettleAsync(new SettleSwapCommand(job, SwapOutcome.Repaired)));

        var view = await InAsync((JobHandler h) => h.GetAsync(job));
        (view.NewSerial, view.Row.UnitOpen).ShouldBe(("G3", false));
        view.Steps.Count.ShouldBeGreaterThanOrEqualTo(3);
        (await InAsync((SerialHandler h) => h.FindAsync("G2"))).Single().State.ShouldBe(SerialState.InStock);
        (await InAsync((SerialHandler h) => h.GapsAsync())).ShouldBeEmpty(); // the unscanned fourth unit was ODD-1

        (await ReportAsync(ReportKind.SalesBySalesperson)).Rows.Single()[3].ShouldBe("40000.00");
        foreach (var kind in Enum.GetValues<ReportKind>().Where(k => (int)k is >= 90 and <= 95))
        {
            (await ReportAsync(kind)).Title.ShouldNotBeNullOrWhiteSpace();
        }
    }
}

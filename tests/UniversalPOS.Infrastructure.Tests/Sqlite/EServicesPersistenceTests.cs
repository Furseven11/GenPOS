using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.EServices;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Reports;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.EServices;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>Sprint 08d on the real encrypted database: services, their fee sales, the drawer, wallets and the void.</summary>
public sealed class EServicesPersistenceTests : IAsyncLifetime
{
    private LocalDatabase _db = null!;

    public async Task InitializeAsync() => _db = await LocalDatabase.CreateAsync();

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        LocalDatabase.DeleteDirectory(_db.Directory);
    }

    private async Task<T> Use<TService, T>(Func<TService, Task<T>> action) where TService : notnull
    {
        await using var scope = _db.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TService>());
    }

    [Fact]
    public async Task A_cash_in_and_a_void_are_saved_with_fee_sale_drawer_and_wallet_lines()
    {
        await _db.CreateBusinessAsync();
        await using (var scope = _db.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin);
        }

        await Use<ShiftHandler, ShiftView>(h => h.OpenAsync(new OpenShiftCommand(1000m)));

        var first = await Use<ServiceHandler, ServiceResult>(h => h.RecordAsync(
            new RecordServiceCommand("GCASH-IN", "0917-555-1234", "Juan", 1000m, null, "GC-778899"), PaperWidth.Mm80));
        var second = await Use<ServiceHandler, ServiceResult>(h => h.RecordAsync(
            new RecordServiceCommand("ECOOP", "ACC 00991", null, 800m, null, "BAT-1"), PaperWidth.Mm80));

        first.Fee.ShouldBe(20m);
        (await _db.WithDbAsync(db => db.Products.CountAsync(p => p.Sku == ServiceHandler.FeeSku))).ShouldBe(1);
        (await _db.WithDbAsync(db => db.ServiceTransactions.Select(t => t.AccountProtected!).FirstAsync())).ShouldNotContain("1234");
        (await Use<ShiftHandler, ShiftStatus>(h => h.GetStatusAsync())).Open!.Expected.ShouldBe(1000m + 1020m + 810m);

        await Use<ServiceHandler, bool>(async h =>
        {
            await h.VoidAsync(new VoidServiceCommand(second.Id, "Wrong account"));
            return true;
        });

        (await Use<ShiftHandler, ShiftStatus>(h => h.GetStatusAsync())).Open!.Expected.ShouldBe(2020m);
        (await _db.WithDbAsync(db => db.Sales.Where(s => s.Id == second.FeeSaleId).Select(s => s.Status).SingleAsync())).ShouldBe(SaleStatus.Voided);
        (await _db.WithDbAsync(db => db.ServiceWalletEntries.CountAsync())).ShouldBe(3);
        var wallets = await Use<ServiceHandler, IReadOnlyList<ServiceWalletRow>>(h => h.ListWalletsAsync());
        wallets.Single(w => w.Code == "GCASH").Balance.ShouldBe(-1000m);
        wallets.Single(w => w.Code == "BILLS").Balance.ShouldBe(0m);
        (await _db.WithDbAsync(db => db.CashMovements.CountAsync(m => m.Kind == CashMovementKind.ServiceOut))).ShouldBe(1);

        var today = await Use<ReportsHandler, DateOnly>(async r => (await r.ResolveAsync(ReportPeriod.Today)).From);
        var list = await Use<ServiceHandler, ServiceList>(h => h.ListAsync(today, today, "778899"));
        list.Rows.Single().Status.ShouldBe(ServiceTransactionStatus.Done);
        (await Use<ServiceHandler, string>(h => h.RevealAccountAsync(first.Id))).ShouldBe("0917-555-1234");
        var report = await Use<ReportsHandler, ReportTable>(r => r.RunAsync(ReportKind.ServicesIncome, today, today));
        report.Totals![4].ShouldBe("20.00");
    }
}

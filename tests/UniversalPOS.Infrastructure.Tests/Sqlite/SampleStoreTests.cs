using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Reports;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Sales;
using UniversalPOS.Infrastructure.Sqlite;
using UniversalPOS.Infrastructure.Sqlite.Persistence;
using UniversalPOS.SampleStore;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>The Beta app's made-up store (docs/BETA.md) on the real encrypted database, filled the way the app does it.</summary>
[Collection(SpeedCollection.Name)]
public sealed class SampleStoreTests : IAsyncLifetime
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
    public async Task An_interrupted_fill_leaves_the_app_empty()
    {
        using var stop = new CancellationTokenSource();
        var fill = SampleStoreBuilder.BuildAsync(new SqliteDatabaseOptions { DatabasePath = _db.DatabasePath }, _db.Keys, "Beta phone",
            DevicePlatform.Android, "0.30.1", DateTimeOffset.UtcNow, new StopAt("Adding customers", stop), stop.Token);

        await Should.ThrowAsync<OperationCanceledException>(() => fill);
        (await Use<FirstUserHandler, StartupState>(h => h.GetStartupStateAsync())).ShouldBe(StartupState.NotSetUp);
        System.IO.Directory.GetFiles(_db.Directory, "*.sample*").ShouldBeEmpty();
    }

    [Fact]
    public async Task The_sample_store_is_full_adds_up_and_is_ready_to_sell()
    {
        var steps = new List<SampleProgress>();
        var result = await SampleStoreBuilder.BuildAsync(new SqliteDatabaseOptions { DatabasePath = _db.DatabasePath }, _db.Keys,
            "Beta phone", DevicePlatform.Android, "0.30.1", DateTimeOffset.UtcNow, new Steps(steps));

        // The running app was not touched: nobody is signed in.
        _db.Services.GetRequiredService<ICurrentSession>().Current.ShouldBeNull();
        steps[^1].Done.ShouldBeInRange(0.9, 1);

        // Made in a work file and copied in whole; the work file is gone.
        System.IO.Directory.GetFiles(_db.Directory, "*.sample*").ShouldBeEmpty();

        // At least 300 products with stock, some low and some out, as the owner asked (Dec 26).
        var stocked = await _db.WithDbAsync(async db => (await db.StockBalances.ToListAsync()).Count(b => b.OnHand.Value > 0));
        stocked.ShouldBeGreaterThan(380);
        (await _db.WithDbAsync(async db => (await db.StockBalances.ToListAsync()).Count(b => b.OnHand.Value < 0))).ShouldBe(0);
        (await _db.WithDbAsync(db => db.Products.CountAsync(p => p.Type == ProductType.Menu))).ShouldBe(26);
        result.Products.ShouldBe(440);
        result.Customers.ShouldBe(45);

        // Three people sign in with the same PIN.
        foreach (var name in new[] { SampleStoreBuilder.CashierUsername, SampleStoreBuilder.ManagerUsername, SampleStoreBuilder.OwnerUsername })
        {
            (await Use<SignInHandler, SessionInfo>(h => h.SignInWithPinAsync(name, SampleStoreBuilder.Pin))).Username.ShouldBe(name);
        }

        var receivables = await Use<CustomerHandler, ReceivablesSummary>(h => h.SummaryAsync());
        receivables.CustomersOwing.ShouldBeGreaterThan(15);
        receivables.TotalOwed.ShouldBe(result.Utang);
        (receivables.Aging.Days1To30 + receivables.Aging.Days31To60).ShouldBeGreaterThan(0);

        // Thirty days of sales, each closed with a Z-reading; the ledgers and hash chains hold.
        (await _db.WithDbAsync(db => db.Sales.CountAsync())).ShouldBe(result.Sales);
        result.Sales.ShouldBeGreaterThan(300);
        (await _db.WithDbAsync(db => db.Sales.CountAsync(s => s.Status == SaleStatus.Voided))).ShouldBe(1);
        (await Use<ReadingHandler, ZCheck>(h => h.CheckZAsync())).NextZCounter.ShouldBe(SampleStoreBuilder.DaysOfSales + 1);
        (await Use<IAuditChainVerifier, AuditChainVerification>(v => v.VerifyAsync())).IsValid.ShouldBeTrue();
        var (from, to) = await Use<ReportsHandler, (DateOnly, DateOnly)>(r => r.ResolveAsync(ReportPeriod.Last30Days));
        var dashboard = await Use<ReportsHandler, DashboardView>(r => r.DashboardAsync(from, to));
        dashboard.GrossProfit.ShouldNotBeNull().ShouldBeGreaterThan(0);
        dashboard.Expenses.ShouldBeGreaterThan(20000m);
        (await Use<SupplierHandler, PayablesSummary>(h => h.SummaryAsync())).SuppliersOwed.ShouldBeGreaterThan(3);
        (await Use<PurchaseOrderHandler, IReadOnlyList<PurchaseOrderRow>>(h => h.ListAsync(openOnly: true))).Count.ShouldBe(2);

        // A tester can start at once.
        await Use<ShiftHandler, ShiftView>(h => h.OpenAsync(new OpenShiftCommand(1000m)));
        var soap = await _db.WithDbAsync(db => db.Products.SingleAsync(p => p.Sku == "SOAP-01"));
        var sale = await Use<CheckoutHandler, CompleteSaleResult>(h => h.CompleteAsync(new CompleteSaleCommand(
            new CartInput(PriceMode.Auto, [new CartLineInput(soap.Id, soap.BaseUnitId, 1)]), [new TenderInput("CASH", 100m)])));
        sale.Total.ShouldBe(28m);
    }

    private sealed class Steps(List<SampleProgress> list) : IProgress<SampleProgress>
    {
        public void Report(SampleProgress value) => list.Add(value);
    }

    private sealed class StopAt(string step, CancellationTokenSource stop) : IProgress<SampleProgress>
    {
        public void Report(SampleProgress value)
        {
            if (value.Step.StartsWith(step, StringComparison.Ordinal))
            {
                stop.Cancel();
            }
        }
    }
}

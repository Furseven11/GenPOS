using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Customers;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Customers;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

[Collection(SpeedCollection.Name)]
public sealed class CustomerPersistenceTests : IAsyncLifetime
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

    private Task<T> Use<TService, T>(Func<TService, Task<T>> action) where TService : notnull =>
        InScopeAsync(sp => action(sp.GetRequiredService<TService>()));

    private async Task<(Guid Rice, Guid Kg)> SetUpAsync()
    {
        await _db.CreateBusinessAsync();
        await Use<SignInHandler, int>(async s =>
        {
            await s.SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin);
            return 0;
        });
        await InScopeAsync(async sp => { await TestShift.EnsureOpenAsync(sp); return 0; });
        var kg = await _db.WithDbAsync(db => db.Units.Where(u => u.Code == "KG").Select(u => u.Id).SingleAsync());
        var exempt = await _db.WithDbAsync(db => db.TaxCategories.Where(t => t.Code == DefaultTaxCategories.VatExempt).Select(t => t.Id).SingleAsync());
        var rice = await InScopeAsync(async sp =>
        {
            var id = await sp.GetRequiredService<ProductManagementHandler>().CreateAsync(new CreateProductCommand("RICE", "Dinorado rice", null,
                ProductType.Stock, kg, exempt, null, null, false, null, 50m));
            await sp.GetRequiredService<InventoryHandler>().SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, "NFA", null,
                null, null, [new StockLineInput(id, kg, 1000, 40m)], Post: true));
            return id;
        });
        return (rice, kg);
    }

    private Task<Guid> AddCustomerAsync(string name, decimal limit) =>
        Use<CustomerHandler, Guid>(h => h.AddAsync(new AddCustomerCommand(null, name, null, null, null, limit)));

    private static CompleteSaleCommand CreditSale(Guid rice, Guid kg, decimal kilos, Guid customer, decimal cash, decimal charge) =>
        new(new CartInput(PriceMode.Auto, [new CartLineInput(rice, kg, kilos)], CustomerId: customer),
            cash > 0 ? [new TenderInput("CASH", cash), new TenderInput(PaymentMethodSetting.AccountCode, charge)] : [new TenderInput(PaymentMethodSetting.AccountCode, charge)]);

    [Fact]
    public async Task Credit_sale_payment_and_voids_round_trip_and_the_balance_equals_the_ledger()
    {
        var (rice, kg) = await SetUpAsync();
        var juan = await AddCustomerAsync("Juan Dela Cruz", 5000);

        var sale = await Use<CheckoutHandler, CompleteSaleResult>(c => c.CompleteAsync(CreditSale(rice, kg, 60, juan, 500, 2500)));
        var pay = await Use<CustomerPaymentHandler, TakePaymentResult>(p => p.TakePaymentAsync(new TakePaymentCommand(juan, 1000, "GCASH", 0, "GC-1")));
        var second = await Use<CheckoutHandler, CompleteSaleResult>(c => c.CompleteAsync(CreditSale(rice, kg, 10, juan, 0, 500)));
        await Use<CheckoutHandler, string>(c => c.VoidAsync(new VoidSaleCommand(second.SaleId, "Wrong customer")));
        await Use<CustomerPaymentHandler, string>(p => p.VoidPaymentAsync(new VoidPaymentCommand(pay.PaymentId, "Bounced")));

        (await _db.WithDbAsync(db => db.Sales.SingleAsync(s => s.Id == sale.SaleId))).CustomerId.ShouldBe(juan);
        var lines = await _db.WithDbAsync(db => db.CustomerTransactions.ToListAsync());
        lines.Count.ShouldBe(5);
        lines.Sum(l => l.Amount.Amount).ShouldBe(2500m);
        var account = await _db.WithDbAsync(db => db.CustomerAccounts.SingleAsync());
        account.Balance.Amount.ShouldBe(2500m);
        account.TransactionCount.ShouldBe(5);
        (await _db.WithDbAsync(db => db.CustomerPayments.SingleAsync())).Status.ShouldBe(CustomerPaymentStatus.Voided);
        (await _db.WithDbAsync(db => db.CustomerPaymentVoids.CountAsync())).ShouldBe(1);

        var details = await Use<CustomerHandler, CustomerDetails>(h => h.GetAsync(juan));
        details.Balance.ShouldBe(2500m);
        details.Aging.Current.ShouldBe(2500m);
        details.RecentLines.Count.ShouldBe(5);
        var today = DateOnly.FromDateTime(DateTime.Now);
        var statement = await Use<CustomerHandler, CustomerStatement>(h => h.StatementAsync(new StatementQuery(juan, today.AddDays(-1), today.AddDays(1))));
        statement.ClosingBalance.ShouldBe(2500m);
        statement.Lines.Count.ShouldBe(5);
        (await Use<CustomerHandler, IReadOnlyList<CustomerPick>>(h => h.SearchAsync("dela"))).Single().Balance.ShouldBe(2500m);
    }

    [Fact]
    public async Task A_failure_while_saving_a_credit_sale_writes_nothing()
    {
        var (rice, kg) = await SetUpAsync();
        var juan = await AddCustomerAsync("Juan", 5000);
        var outboxBefore = await _db.WithDbAsync(db => db.SyncOutbox.CountAsync());
        await _db.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER fail_ledger BEFORE INSERT ON customer_transactions BEGIN SELECT RAISE(ABORT, 'disk full'); END;"));

        await Should.ThrowAsync<DbUpdateException>(() => Use<CheckoutHandler, CompleteSaleResult>(c => c.CompleteAsync(CreditSale(rice, kg, 2, juan, 0, 100))));

        (await _db.WithDbAsync(db => db.Sales.CountAsync())).ShouldBe(0);
        (await _db.WithDbAsync(db => db.CustomerAccounts.CountAsync())).ShouldBe(0);
        (await _db.WithDbAsync(db => db.StockBalances.SingleAsync(b => b.ProductId == rice))).OnHand.Value.ShouldBe(1000m);
        (await _db.WithDbAsync(db => db.SyncOutbox.CountAsync())).ShouldBe(outboxBefore);
    }

    [Fact]
    public async Task Upgrading_a_sprint_05_database_adds_customer_tables_and_permissions_once()
    {
        var (rice, kg) = await SetUpAsync();
        await Use<CheckoutHandler, CompleteSaleResult>(c => c.CompleteAsync(new CompleteSaleCommand(
            new CartInput(PriceMode.Auto, [new CartLineInput(rice, kg, 1)]), [new TenderInput("CASH", 50)])));
        await _db.WithDbAsync(async db =>
        {
            await db.GetService<IMigrator>().MigrateAsync("20261212130211_S5_Sales");
            await db.Database.ExecuteSqlRawAsync("DELETE FROM role_permissions WHERE permission_key LIKE 'customers.%'");
            await db.Database.ExecuteSqlRawAsync("UPDATE app_settings SET value = '4' WHERE key = 'identity.permission_catalog_version'");
            return 0;
        });
        var dir = _db.Directory;
        var keys = _db.Keys;
        await _db.DisposeAsync();
        SqliteConnection.ClearAllPools();

        _db = await LocalDatabase.CreateAsync(dir, keys);
        await Use<StartupUpgradeHandler, int>(async u =>
        {
            await u.RunAsync();
            return 0;
        });

        (await _db.WithDbAsync(db => db.Sales.CountAsync())).ShouldBe(1);
        (await _db.WithDbAsync(db => db.Customers.CountAsync())).ShouldBe(0);
        var roles = await _db.WithDbAsync(db => db.Roles.ToListAsync());
        var cashier = roles.Single(r => r.Code == SystemRoles.Cashier).PermissionKeys;
        cashier.ShouldContain(Permissions.CustomersCharge);
        cashier.ShouldNotContain(Permissions.CustomersCreditOverLimit);
        roles.Single(r => r.Code == SystemRoles.Manager).PermissionKeys.ShouldContain(Permissions.CustomersAdjust);
        cashier.Count(k => k == Permissions.CustomersCharge).ShouldBe(1);
    }

    [Fact]
    public async Task Search_with_5000_customers_is_fast_and_a_year_statement_is_fast()
    {
        await SetUpAsync();
        var tenant = await _db.WithDbAsync(db => db.Tenants.Select(t => t.Id).SingleAsync());
        var branch = await _db.WithDbAsync(db => db.Branches.Select(b => b.Id).SingleAsync());
        var device = await _db.WithDbAsync(db => db.Devices.Select(d => d.Id).FirstAsync());
        var user = await _db.WithDbAsync(db => db.Users.Select(u => u.Id).FirstAsync());
        var start = DateTimeOffset.UtcNow.AddDays(-365);
        Guid busy = Guid.Empty;
        await _db.WithDbAsync(async db =>
        {
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            for (var i = 1; i <= 5000; i++)
            {
                var c = new Customer(Guid.CreateVersion7(), tenant, $"C{i:0000}", $"Customer number {i}", $"0917{i:0000000}", null, null, new Money(5000),
                    null, start, null);
                db.Customers.Add(c);
                if (i == 1)
                {
                    busy = c.Id;
                }
            }

            return await db.SaveChangesAsync();
        });
        await _db.WithDbAsync(async db =>
        {
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            var account = new CustomerAccount(Guid.CreateVersion7(), tenant, branch, busy, start);
            db.CustomerAccounts.Add(account);
            for (var d = 0; d < 365; d++)
            {
                var when = start.AddDays(d);
                db.CustomerTransactions.Add(account.Post(Guid.CreateVersion7(), device, user, CustomerTransactionType.Charge, new Money(300),
                    new CustomerReference("sale", Guid.CreateVersion7(), $"SAL-{d}"), null, null, null, when, null));
                db.CustomerTransactions.Add(account.Post(Guid.CreateVersion7(), device, user, CustomerTransactionType.Payment, new Money(-250),
                    new CustomerReference("payment", Guid.CreateVersion7(), $"PAY-{d}"), null, null, null, when.AddHours(1), null));
            }

            return await db.SaveChangesAsync();
        });
        await Use<CustomerHandler, IReadOnlyList<CustomerPick>>(h => h.SearchAsync("number 42")); // warm-up

        var watch = Stopwatch.StartNew();
        var found = await Use<CustomerHandler, IReadOnlyList<CustomerPick>>(h => h.SearchAsync("number 4999"));
        watch.Stop();
        found.Single().Code.ShouldBe("C4999");
        watch.ElapsedMilliseconds.ShouldBeLessThan(100);

        var today = DateOnly.FromDateTime(DateTime.Now);
        watch.Restart();
        var statement = await Use<CustomerHandler, CustomerStatement>(h => h.StatementAsync(new StatementQuery(busy, today.AddDays(-366), today)));
        watch.Stop();
        statement.Lines.Count.ShouldBe(730);
        statement.ClosingBalance.ShouldBe(365 * 50m);
        watch.ElapsedMilliseconds.ShouldBeLessThan(500);
    }
}

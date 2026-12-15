using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Expenses;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Purchasing;
using UniversalPOS.Application.Reports;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Expenses;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Purchasing;
using UniversalPOS.Domain.Sales;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>Sprint 08 on the real encrypted database: suppliers, payables, purchase orders, expenses, reports, upgrade, speed.</summary>
[Collection(SpeedCollection.Name)]
public sealed class PurchasingPersistenceTests : IAsyncLifetime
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

    private Task SignInAsync() => InScopeAsync(async sp =>
        await sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin));

    private Task<ShiftView> OpenShiftAsync(decimal fund = 1000m) => Use<ShiftHandler, ShiftView>(h => h.OpenAsync(new OpenShiftCommand(fund)));

    private async Task<(Guid Product, Guid Pc)> ItemAsync(string sku = "SOAP")
    {
        var pc = await _db.WithDbAsync(db => db.Units.Where(u => u.Code == "PC").Select(u => u.Id).SingleAsync());
        var vat = await _db.WithDbAsync(db => db.TaxCategories.Where(t => t.Code == DefaultTaxCategories.Vat).Select(t => t.Id).SingleAsync());
        var id = await Use<ProductManagementHandler, Guid>(h => h.CreateAsync(new CreateProductCommand(sku, "Bath soap " + sku, null,
            ProductType.Stock, pc, vat, null, null, false, null, 112m)));
        return (id, pc);
    }

    private Task<Guid> SupplierAsync(string name, int? terms) =>
        Use<SupplierHandler, Guid>(h => h.AddAsync(new AddSupplierCommand(null, new SupplierInput(name, null, null, null, "123-456-789-000", terms, null))));

    private Task<EditStockDocumentResult> DeliverAsync(Guid supplier, Guid product, Guid unit, decimal qty, decimal cost,
        SupplierPaymentInput? payment = null, Guid? orderId = null) =>
        Use<InventoryHandler, EditStockDocumentResult>(h => h.SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, null, "SI", null,
            null, [new StockLineInput(product, unit, qty, cost)], Post: true, SupplierId: supplier, PurchaseOrderId: orderId, Payment: payment)));

    private Task<CompleteSaleResult> SellAsync(Guid product, Guid unit, decimal qty = 1) =>
        Use<CheckoutHandler, CompleteSaleResult>(c => c.CompleteAsync(new CompleteSaleCommand(
            new CartInput(PriceMode.Auto, [new CartLineInput(product, unit, qty)]), [new TenderInput("CASH", 112m * qty)])));

    private Task<DateOnly> TodayAsync() =>
        Use<ReportsHandler, DateOnly>(async r => (await r.ResolveAsync(ReportPeriod.Today)).From);

    [Fact]
    public async Task Suppliers_orders_payments_and_expenses_are_saved_and_the_reports_reconcile()
    {
        await _db.CreateBusinessAsync();
        await SignInAsync();
        var (item, pc) = await ItemAsync();
        var nfa = await SupplierAsync("NFA Trading", 30);
        var cash = await SupplierAsync("Cash Supplier", null);

        var orderId = await Use<PurchaseOrderHandler, Guid>(h => h.SaveAsync(new SavePurchaseOrderCommand(null, nfa, null, null,
            [new PurchaseOrderLineInput(item, pc, 100, 50m)], MarkOrdered: true)));
        var draft = await Use<PurchaseOrderHandler, Guid>(h => h.StartDeliveryAsync(orderId));
        await Use<InventoryHandler, int>(async h =>
        {
            await h.SaveDraftAsync(new SaveStockDocumentCommand(draft, null, "SI-1", null, null, [new StockLineInput(item, pc, 60, 50m)], SupplierId: nfa,
                PurchaseOrderId: orderId));
            await h.PostAsync(new PostStockDocumentCommand(draft));
            return 0;
        });
        await DeliverAsync(cash, item, pc, 10, 55m, new SupplierPaymentInput("GCASH", false, "G-1"));

        await OpenShiftAsync(2000m);
        for (var i = 0; i < 5; i++)
            await SellAsync(item, pc);
        var (paid, slip) = await Use<SupplierHandler, (SupplierPaymentResult, Application.Abstractions.Hardware.ReceiptDocument?)>(h =>
            h.PayAsync(new PaySupplierCommand(nfa, 1000m, new SupplierPaymentInput("CASH", true, null), "Part payment"), PaperWidth.Mm80));
        slip.ShouldNotBeNull();
        await Use<ExpenseHandler, ExpenseResult>(h => h.RecordAsync(new RecordExpenseCommand(null, "TRANSPORT", "Tricycle", 80m, ExpensePaidFrom.Drawer,
            null, null, null), PaperWidth.Mm80));
        await Use<ExpenseHandler, ExpenseResult>(h => h.RecordAsync(new RecordExpenseCommand(null, "RENT", "December rent", 5000m, ExpensePaidFrom.Outside,
            "Bank", "TRX-1", null), PaperWidth.Mm80));

        paid.Balance.ShouldBe(2000m);
        (await Use<PurchaseOrderHandler, PurchaseOrderDetails>(h => h.GetAsync(orderId))).Status.ShouldBe(PurchaseOrderStatus.PartlyReceived);
        var details = await Use<SupplierHandler, SupplierDetails>(h => h.GetAsync(nfa));
        details.Balance.ShouldBe(2000m);
        details.Tin.ShouldBe("123-456-789-000");
        (await _db.WithDbAsync(db => db.Suppliers.Select(s => s.TinProtected ?? "").FirstAsync())).ShouldNotContain("123-456");
        (await Use<ShiftHandler, ShiftStatus>(h => h.GetStatusAsync())).Open!.Expected.ShouldBe(2000m + 5 * 112m - 1000m - 80m);

        var today = await TodayAsync();
        var dash = await Use<ReportsHandler, DashboardView>(r => r.DashboardAsync(today, today));
        dash.SalesCount.ShouldBe(5);
        dash.NetSales.ShouldBe(500m);
        dash.Cogs.ShouldNotBeNull();
        dash.Expenses.ShouldBe(5080m);
        dash.Payables.ShouldBe(2000m);
        dash.Methods.Single().Amount.ShouldBe(560m);
        var netOnTerminal = await _db.WithDbAsync(db => db.TerminalTotals.ToListAsync());
        netOnTerminal.Sum(t => t.NetSales.Amount).ShouldBe(dash.SalesWithVat);

        var purchases = await Use<ReportsHandler, ReportTable>(r => r.RunAsync(ReportKind.PurchasesBySupplier, today, today));
        purchases.Totals![^1].ShouldBe("3550.00");
        var byProduct = await Use<ReportsHandler, ReportTable>(r => r.RunAsync(ReportKind.SalesByProduct, today, today));
        byProduct.Rows.Single()[^1].ShouldBe("560.00");
        (await Use<ReportsHandler, ReportTable>(r => r.RunAsync(ReportKind.ProfitByCategory, today, today))).Rows.Single()[0].ShouldBe("No category");
        (await Use<ReportsHandler, ReportTable>(r => r.RunAsync(ReportKind.SalesByCashier, today, today))).Rows.Single()[2].ShouldBe("5");
        (await Use<ReportsHandler, ReportTable>(r => r.RunAsync(ReportKind.StockOnHand, today, today))).Rows.Single()[3].ShouldBe("65");
        (await Use<ReportsHandler, ReportTable>(r => r.RunAsync(ReportKind.ExpensesByCategory, today, today))).Totals![^1].ShouldBe("5080.00");
        (await Use<ReportsHandler, ReportTable>(r => r.RunAsync(ReportKind.SupplierBalances, today, today))).Totals![3].ShouldBe("2000.00");
        var tax = await Use<BirReportsHandler, ReportTable>(r => r.RunAsync(BirReportKind.SalesSummaryByTax, today, today));
        tax.Rows.Single()[tax.Columns.ToList().IndexOf("Total sales")].ShouldBe("560.00");
        tax.Rows.Single()[tax.Columns.ToList().IndexOf("VAT")].ShouldBe("60.00");
    }

    [Fact]
    public async Task A_failed_supplier_payment_writes_no_cash_out_and_no_ledger_line()
    {
        await _db.CreateBusinessAsync();
        await SignInAsync();
        var (item, pc) = await ItemAsync();
        var nfa = await SupplierAsync("NFA Trading", 30);
        await DeliverAsync(nfa, item, pc, 100, 50m);
        await OpenShiftAsync(500m);

        await Should.ThrowAsync<ValidationException>(() => Use<SupplierHandler, (SupplierPaymentResult, Application.Abstractions.Hardware.ReceiptDocument?)>(h =>
            h.PayAsync(new PaySupplierCommand(nfa, 800m, new SupplierPaymentInput("CASH", true, null), null), PaperWidth.Mm80)));
        await Should.ThrowAsync<ValidationException>(() => Use<SupplierHandler, (SupplierPaymentResult, Application.Abstractions.Hardware.ReceiptDocument?)>(h =>
            h.PayAsync(new PaySupplierCommand(nfa, 600m, new SupplierPaymentInput("NOPE", false, "X"), null), PaperWidth.Mm80)));

        (await _db.WithDbAsync(db => db.CashMovements.CountAsync())).ShouldBe(0);
        (await _db.WithDbAsync(db => db.SupplierTransactions.CountAsync())).ShouldBe(1);
        (await _db.WithDbAsync(db => db.SupplierAccounts.Select(a => a.Balance).SingleAsync())).Amount.ShouldBe(5000m);
    }

    [Fact]
    public async Task Upgrading_a_sprint_07_database_keeps_old_deliveries_and_lists_old_expense_cash_outs()
    {
        await _db.CreateBusinessAsync();
        await SignInAsync();
        var (item, pc) = await ItemAsync();
        await Use<InventoryHandler, EditStockDocumentResult>(h => h.SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, "Old Supplier",
            null, null, null, [new StockLineInput(item, pc, 10, 50m)], Post: true)));
        await OpenShiftAsync();
        await SellAsync(item, pc);
        await Use<ShiftHandler, CashSlipResult>(h => h.CashMoveAsync(new CashMoveCommand(false, CashReason.Expense, 45m, "Ice"), PaperWidth.Mm80));
        await _db.WithDbAsync(async db =>
        {
            await db.GetService<IMigrator>().MigrateAsync("20261213013751_S7_CashSessions");
            await db.Database.ExecuteSqlRawAsync("DELETE FROM role_permissions WHERE permission_key LIKE 'suppliers.%' OR permission_key LIKE 'purchases.%' " +
                                                 "OR permission_key LIKE 'expenses.%' OR permission_key LIKE 'reports.%' OR permission_key LIKE 'bir.%'");
            await db.Database.ExecuteSqlRawAsync("UPDATE app_settings SET value = '7' WHERE key = 'identity.permission_catalog_version'");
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
        await SignInAsync();

        (await _db.WithDbAsync(db => db.StockDocuments.Select(d => d.Supplier).SingleAsync())).ShouldBe("Old Supplier");
        var today = await TodayAsync();
        var list = await Use<ExpenseHandler, ExpenseList>(h => h.ListAsync(today, today));
        list.Uncategorised.Single().Amount.ShouldBe(45m);
        list.Total.ShouldBe(45m);
        await Use<ExpenseHandler, Guid>(h => h.CategoriseAsync(new CategoriseExpenseCommand(list.Uncategorised[0].CashMovementId, "MISC", "Ice")));
        var after = await Use<ExpenseHandler, ExpenseList>(h => h.ListAsync(today, today));
        after.Uncategorised.ShouldBeEmpty();
        after.Total.ShouldBe(45m);
        var dash = await Use<ReportsHandler, DashboardView>(r => r.DashboardAsync(today, today));
        dash.ShowsProfit.ShouldBeTrue();
        dash.Cogs.ShouldBe(50m); // cost_total filled in for the sale made before the upgrade
        dash.GrossProfit.ShouldBe(50m);
    }

    [Fact]
    public async Task The_dashboard_for_30_days_of_a_busy_store_is_fast()
    {
        await _db.CreateBusinessAsync();
        await SignInAsync();
        var (item, pc) = await ItemAsync();
        await Use<InventoryHandler, EditStockDocumentResult>(h => h.SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, "Supplier",
            null, null, null, [new StockLineInput(item, pc, 100000, 50m)], Post: true)));
        await OpenShiftAsync();
        for (var i = 0; i < 300; i++)
            await SellAsync(item, pc);

        // Copy the 300 sales 100 times, each copy 7 hours further back: 30,000 sales over about 29 days.
        await _db.WithDbAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TABLE copies AS WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 99) " +
                "SELECT old, i, upper(substr(h,1,8)||'-'||substr(h,9,4)||'-'||substr(h,13,4)||'-'||substr(h,17,4)||'-'||substr(h,21,12)) AS new " +
                "FROM (SELECT s.id AS old, n.i AS i, hex(randomblob(16)) AS h FROM sales s, n)");
            await CopyAsync(db, "sales", "s", "c.old = s.id", new()
            {
                ["id"] = "c.new",
                ["number"] = "s.number || '-' || c.i",
                ["invoice_number"] = "NULL",
                ["occurred_at"] = "strftime('%Y-%m-%dT%H:%M:%S', s.occurred_at, '-' || (c.i * 7) || ' hours') || '.0000000Z'",
            });
            await CopyAsync(db, "sale_lines", "s", "c.old = s.sale_id", new() { ["sale_id"] = "c.new" });
            await CopyAsync(db, "sale_payments", "s", "c.old = s.sale_id", new() { ["sale_id"] = "c.new" });
            await db.Database.ExecuteSqlRawAsync("DROP TABLE copies");
            return 0;
        });
        (await _db.WithDbAsync(db => db.Sales.CountAsync())).ShouldBe(30_000);

        var (from, to) = await Use<ReportsHandler, (DateOnly, DateOnly)>(r => r.ResolveAsync(ReportPeriod.Last30Days));
        var watch = Stopwatch.StartNew();
        var dash = await Use<ReportsHandler, DashboardView>(r => r.DashboardAsync(from, to));
        watch.Stop();
        dash.SalesCount.ShouldBe(30_000);
        dash.NetSales.ShouldBe(3_000_000m);
        dash.GrossProfit.ShouldBe(30_000m * 50m);
        watch.ElapsedMilliseconds.ShouldBeLessThan(2000, "the 30-day dashboard over 30,000 sales");

        foreach (var option in ReportsHandler.Options)
        {
            watch.Restart();
            await Use<ReportsHandler, ReportTable>(r => r.RunAsync(option.Kind, from, to));
            watch.Stop();
            watch.ElapsedMilliseconds.ShouldBeLessThan(3000, option.Title);
        }
    }

    /// <summary>INSERT … SELECT copying every column of a table, with some columns replaced by expressions.</summary>
    private static async Task CopyAsync(LocalDbContext db, string table, string alias, string join, Dictionary<string, string> overrides)
    {
        var connection = db.Database.GetDbConnection();
        var columns = new List<string>();
        await db.Database.OpenConnectionAsync();
        try
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = $"PRAGMA table_info({table})";
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                columns.Add(r.GetString(1));
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }

        var select = string.Join(", ", columns.Select(c => overrides.TryGetValue(c, out var e) ? e : $"{alias}.{c}"));
#pragma warning disable EF1002 // Table and column names come from the schema, not from input.
        await db.Database.ExecuteSqlRawAsync($"INSERT INTO {table} ({string.Join(", ", columns)}) SELECT {select} FROM {table} {alias} JOIN copies c ON {join}");
#pragma warning restore EF1002
    }
}

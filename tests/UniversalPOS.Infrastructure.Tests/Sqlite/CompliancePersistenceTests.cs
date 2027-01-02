using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Security;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>Sprint 06 on the real encrypted database: series, rollback, totals, e-journal chain, field encryption, upgrade, speed.</summary>
[Collection(SpeedCollection.Name)]
public sealed class CompliancePersistenceTests : IAsyncLifetime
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

    private async Task SignInAsync()
    {
        await InScopeAsync(async sp => await sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin));
        await InScopeAsync(async sp => { await TestShift.EnsureOpenAsync(sp); return 0; });
    }

    private Task<Guid> UnitAsync(string code) => _db.WithDbAsync(db => db.Units.Where(u => u.Code == code).Select(u => u.Id).SingleAsync());

    private Task<Guid> TaxAsync(string code) => _db.WithDbAsync(db => db.TaxCategories.Where(t => t.Code == code).Select(t => t.Id).SingleAsync());

    /// <summary>A VAT medicine flagged SC/PWD at ₱112 with 100 in stock.</summary>
    private async Task<(Guid Product, Guid Pc)> MedicineAsync()
    {
        var pc = await UnitAsync("PC");
        var vat = await TaxAsync(DefaultTaxCategories.Vat);
        var id = await InScopeAsync(async sp =>
        {
            var products = sp.GetRequiredService<ProductManagementHandler>();
            var id = await products.CreateAsync(new CreateProductCommand("MED", "Paracetamol 500", null, ProductType.Stock, pc, vat, null, null,
                false, null, 112m));
            await products.SetComplianceFlagsAsync(new SetProductComplianceFlagsCommand(id, true, false, true));
            await sp.GetRequiredService<InventoryHandler>().SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, "Supplier",
                null, null, null, [new StockLineInput(id, pc, 100, 50m)], Post: true));
            return id;
        });
        return (id, pc);
    }

    private Task<CompleteSaleResult> SellAsync(Guid product, Guid unit, decimal qty, decimal cash, SpecialDiscountInput? special = null) =>
        Use<CheckoutHandler, CompleteSaleResult>(c => c.CompleteAsync(new CompleteSaleCommand(
            new CartInput(PriceMode.Auto, [new CartLineInput(product, unit, qty)], Special: special), [new TenderInput("CASH", cash)])));

    /// <summary>Sprint 49: the handwritten replacement survives in the database.</summary>
    [Fact]
    public async Task Handwritten_replacement_round_trips()
    {
        await _db.CreateBusinessAsync();
        await SignInAsync();
        var (med, pc) = await MedicineAsync();
        var sale = await SellAsync(med, pc, 1, 112);
        await Use<HandwrittenDocumentHandler, HandwrittenView>(h => h.RecordAsync(
            new RecordHandwrittenCommand(sale.SaleId, "B-7", DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8)), "Buyer asked")));

        (await Use<HandwrittenDocumentHandler, HandwrittenView?>(h => h.GetAsync(sale.SaleId)))!.ManualNumber.ShouldBe("B-7");
        await Should.ThrowAsync<Application.Common.ValidationException>(() =>
            Use<CheckoutHandler, string>(c => c.VoidAsync(new VoidSaleCommand(sale.SaleId, "Wrong"))));
        (await _db.WithDbAsync(db => db.Sales.SingleAsync(s => s.Id == sale.SaleId))).Status.ShouldBe(SaleStatus.Completed);
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
        var summary = await Use<Application.Reports.BirReportsHandler, Application.Reports.ReportTable>(h =>
            h.RunAsync(Application.Reports.BirReportKind.ManualInvoices, day, day));
        summary.Rows.Single().ShouldContain("B-7");
        (await Use<AuditLogViewer, IReadOnlyList<AuditTrailRow>>(a => a.RowsAsync(day, day, "sale.manual", 10)))[0].NewValues!.ShouldContain("B-7");
    }

    [Fact]
    public async Task Series_totals_journal_and_a_special_discount_sale_round_trip_and_a_return_is_kept()
    {
        await _db.CreateBusinessAsync();
        await SignInAsync();
        var (med, pc) = await MedicineAsync();

        var first = await SellAsync(med, pc, 2, 224);
        var senior = await SellAsync(med, pc, 1, 80, new SpecialDiscountInput("SC", "Lola Remedios", "OSCA-12345", "123-456-789"));
        var voided = await Use<CheckoutHandler, string>(c => c.VoidAsync(new VoidSaleCommand(first.SaleId, "Wrong")));
        var returned = await Use<ReturnHandler, ReturnSaleResult>(r => r.ReturnAsync(new ReturnSaleCommand(senior.SaleId,
            [new ReturnLineInput(1, 1)], "CASH", "Allergy")));

        senior.SeriesNumber.ShouldBe("0000000002");
        voided.ShouldBe("0000000001");
        returned.Number.ShouldBe("0000000001");
        returned.Refund.ShouldBe(80m);
        var sale = await _db.WithDbAsync(db => db.Sales.SingleAsync(s => s.Id == senior.SaleId));
        sale.Total.Amount.ShouldBe(80m);
        sale.VatExemptions.Amount.ShouldBe(12m);
        sale.SpecialDiscounts.Amount.ShouldBe(20m);
        sale.Lines[0].SpecialKind.ShouldBe(Domain.Compliance.SpecialDiscountKind.Qualified);
        (await _db.WithDbAsync(db => db.SaleReturns.SingleAsync())).Lines.Single().Amount.Amount.ShouldBe(80m);
        (await _db.WithDbAsync(db => db.StockBalances.SingleAsync(b => b.ProductId == med))).OnHand.Value.ShouldBe(100m);
        var series = await _db.WithDbAsync(db => db.DocumentSeries.ToListAsync());
        series.Single(s => s.Type == Domain.Compliance.SeriesType.Invoice).LastNumber.ShouldBe(2);

        var totals = await Use<EJournalHandler, TerminalTotalsView>(h => h.TotalsAsync());
        totals.GrandTotal.ShouldBe(304m);
        totals.TotalsMatch.ShouldBeTrue();
        totals.Returns.ShouldBe(80m);
        (await Use<EJournalHandler, EJournalVerification>(h => h.VerifyAsync())).IsValid.ShouldBeTrue();
        (await _db.WithDbAsync(db => db.EJournal.CountAsync())).ShouldBe(4);

        // The ID number and TIN are not in the database in clear text.
        var raw = await _db.WithDbAsync(async db =>
        {
            var conn = db.Database.GetDbConnection();
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id_number_encrypted || '|' || tin_encrypted FROM discount_beneficiaries";
            return (string)(await cmd.ExecuteScalarAsync())!;
        });
        raw.ShouldStartWith("v1:");
        raw.ShouldNotContain("12345");
        raw.ShouldNotContain("456");
    }

    [Fact]
    public async Task A_failed_sale_uses_no_invoice_number_adds_nothing_to_the_grand_total_and_leaves_no_journal_entry()
    {
        await _db.CreateBusinessAsync();
        await SignInAsync();
        var (med, pc) = await MedicineAsync();
        await SellAsync(med, pc, 1, 112);
        await _db.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER fail_payments BEFORE INSERT ON sale_payments BEGIN SELECT RAISE(ABORT, 'disk full'); END;"));

        await Should.ThrowAsync<DbUpdateException>(() => SellAsync(med, pc, 1, 112));

        (await _db.WithDbAsync(db => db.TerminalTotals.CountAsync())).ShouldBe(1);
        (await _db.WithDbAsync(db => db.EJournal.CountAsync())).ShouldBe(1);
        (await _db.WithDbAsync(db => db.DocumentSeries.SingleAsync(s => s.Type == SeriesType.Invoice))).LastNumber.ShouldBe(1);
        await _db.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_payments"));
        (await SellAsync(med, pc, 1, 112)).SeriesNumber.ShouldBe("0000000002");
        (await Use<EJournalHandler, TerminalTotalsView>(h => h.TotalsAsync())).GrandTotal.ShouldBe(224m);
    }

    [Fact]
    public async Task A_changed_journal_entry_breaks_the_chain()
    {
        await _db.CreateBusinessAsync();
        await SignInAsync();
        var (med, pc) = await MedicineAsync();
        for (var i = 0; i < 3; i++)
        {
            await SellAsync(med, pc, 1, 112);
        }

        await _db.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE ejournal_entries SET text = text || ' ' WHERE sequence = 2"));

        var check = await Use<EJournalHandler, EJournalVerification>(h => h.VerifyAsync());
        check.IsValid.ShouldBeFalse();
        check.FirstBrokenSequence.ShouldBe(2);
    }

    [Fact]
    public async Task Field_protection_round_trips_uses_a_fresh_nonce_and_rejects_tampering()
    {
        var protector = _db.Services.GetRequiredService<IFieldProtector>();

        var a = await protector.ProtectAsync("OSCA-12345");
        var b = await protector.ProtectAsync("OSCA-12345");

        a.ShouldNotBe(b);
        (await protector.UnprotectAsync(a)).ShouldBe("OSCA-12345");
        (await protector.LookupAsync("x", "OSCA12345")).ShouldBe(await protector.LookupAsync("x", "OSCA12345"));
        var bytes = Convert.FromBase64String(a[3..]);
        bytes[^1] ^= 1;
        await Should.ThrowAsync<CryptographicException>(() => protector.UnprotectAsync("v1:" + Convert.ToBase64String(bytes)));
    }

    [Fact]
    public async Task Upgrading_a_sprint_05b_database_keeps_old_sales_and_starts_the_series_at_one()
    {
        await _db.CreateBusinessAsync();
        await SignInAsync();
        var (med, pc) = await MedicineAsync();
        var old = await SellAsync(med, pc, 1, 112);
        await _db.WithDbAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("DELETE FROM ejournal_entries; DELETE FROM terminal_totals; DELETE FROM terminal_total_balances; " +
                                                 "DELETE FROM document_series;");
            await db.GetService<IMigrator>().MigrateAsync("20261212135628_S5b_Customers");
            await db.Database.ExecuteSqlRawAsync("DELETE FROM role_permissions WHERE permission_key IN ('sales.return', 'sales.special_discount', " +
                                                 "'bir.settings', 'ejournal.view', 'ejournal.export')");
            await db.Database.ExecuteSqlRawAsync("UPDATE app_settings SET value = '5' WHERE key = 'identity.permission_catalog_version'");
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

        var kept = await _db.WithDbAsync(db => db.Sales.SingleAsync());
        kept.Number.ShouldBe(old.Number);
        kept.InvoiceNumber.ShouldBeNull();
        (await _db.WithDbAsync(db => db.Products.SingleAsync(p => p.Id == med))).Returnable.ShouldBeTrue();
        var roles = await _db.WithDbAsync(db => db.Roles.ToListAsync());
        roles.Single(r => r.Code == SystemRoles.Cashier).PermissionKeys.ShouldContain(Permissions.SalesSpecialDiscount);
        roles.Single(r => r.Code == SystemRoles.Cashier).PermissionKeys.ShouldNotContain(Permissions.SalesReturn);
        roles.Single(r => r.Code == SystemRoles.Manager).PermissionKeys.ShouldContain(Permissions.SalesReturn);
        (await SellAsync(med, pc, 1, 112)).SeriesNumber.ShouldBe("0000000001");
    }

    [Fact]
    public async Task A_special_discount_sale_is_fast_and_a_month_of_journal_exports_quickly()
    {
        await _db.CreateBusinessAsync();
        await SignInAsync();
        var (med, pc) = await MedicineAsync();
        await SellAsync(med, pc, 1, 80, new SpecialDiscountInput("SC", "Warm Up", "WARM-0001"));

        // Median of three whole sales, for the same reason as the appends below: one slow tick on a shared runner must not decide.
        var saleTimes = new List<long>();
        for (var n = 0; n < 3; n++)
        {
            var watch = Stopwatch.StartNew();
            await SellAsync(med, pc, 1, 80, new SpecialDiscountInput("SC", "Lola Remedios", "OSCA-12345"));
            watch.Stop();
            saleTimes.Add(watch.ElapsedMilliseconds);
        }

        saleTimes.Order().ElementAt(1).ShouldBeLessThan(300);

        // About a busy month: 3,000 documents of ~40 lines each.
        var tenant = await _db.WithDbAsync(db => db.Tenants.Select(t => t.Id).SingleAsync());
        var branch = await _db.WithDbAsync(db => db.Branches.Select(b => b.Id).SingleAsync());
        var device = await _db.WithDbAsync(db => db.Devices.Select(d => d.Id).FirstAsync());
        var text = string.Join('\n', Enumerable.Range(1, 40).Select(i => $"Line {i} of a printed document with some text"));
        var appendWatch = new Stopwatch();
        var appendTimes = new List<long>();
        await InScopeAsync(async sp =>
        {
            var journal = sp.GetRequiredService<IEJournal>();
            var uow = sp.GetRequiredService<IUnitOfWork>();
            for (var batch = 0; batch < 30; batch++)
            {
                await uow.ExecuteAsync(async ct =>
                {
                    for (var i = 0; i < 100; i++)
                    {
                        await journal.AppendAsync(new EJournalInput(tenant, branch, device, null, "SALE", Guid.CreateVersion7(), $"B{batch}-{i}", text), ct);
                    }
                });
            }

            // Median of five single appends, so one slow tick on a shared CI runner doesn't decide the result. The append runs
            // inside the document's transaction, so it is timed there; the commit (disk flush) belongs to the sale's 300 ms budget.
            for (var n = 0; n < 5; n++)
            {
                await uow.ExecuteAsync(async ct =>
                {
                    appendWatch.Restart();
                    await journal.AppendAsync(new EJournalInput(tenant, branch, device, null, "SALE", Guid.CreateVersion7(), $"ONE-{n}", text), ct);
                    appendWatch.Stop();
                });
                appendTimes.Add(appendWatch.ElapsedMilliseconds);
            }

            return 0;
        });
        appendTimes.Order().ElementAt(2).ShouldBeLessThan(20);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var exportWatch = Stopwatch.StartNew();
        var file = await Use<EJournalHandler, ExportFile>(h => h.ExportAsync(today.AddDays(-30), today.AddDays(1), ExportFormat.Text));
        exportWatch.Stop();
        file.Count.ShouldBeGreaterThan(3000);
        exportWatch.ElapsedMilliseconds.ShouldBeLessThan(3000);
    }
}

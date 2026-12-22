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
using UniversalPOS.Application.Compliance;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Inventory;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Inventory;
using UniversalPOS.Domain.Sales;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>Sprint 07 on the real encrypted database: shifts, X- and Z-readings, rollback, upgrade, speed.</summary>
[Collection(SpeedCollection.Name)]
public sealed class CashPersistenceTests : IAsyncLifetime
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

    private async Task<CloseShiftResult> CloseExactAsync()
    {
        var expected = (await Use<ShiftHandler, ShiftStatus>(h => h.GetStatusAsync())).Open!.Expected;
        return await Use<ShiftHandler, CloseShiftResult>(h => h.CloseAsync(new CloseShiftCommand(new CountInput(null, expected), null),
            PaperWidth.Mm80));
    }

    /// <summary>A VAT item at ₱112 with plenty of stock.</summary>
    private async Task<(Guid Product, Guid Pc)> ItemAsync()
    {
        var pc = await _db.WithDbAsync(db => db.Units.Where(u => u.Code == "PC").Select(u => u.Id).SingleAsync());
        var vat = await _db.WithDbAsync(db => db.TaxCategories.Where(t => t.Code == DefaultTaxCategories.Vat).Select(t => t.Id).SingleAsync());
        var id = await InScopeAsync(async sp =>
        {
            var id = await sp.GetRequiredService<ProductManagementHandler>().CreateAsync(new CreateProductCommand("SOAP", "Bath soap", null,
                ProductType.Stock, pc, vat, null, null, false, null, 112m));
            await sp.GetRequiredService<InventoryHandler>().SaveAsync(new EditStockDocumentCommand(null, StockDocumentType.Delivery, "Supplier",
                null, null, null, [new StockLineInput(id, pc, 100000, 50m)], Post: true));
            return id;
        });
        return (id, pc);
    }

    private Task<CompleteSaleResult> SellAsync(Guid product, Guid unit, decimal qty = 1) =>
        Use<CheckoutHandler, CompleteSaleResult>(c => c.CompleteAsync(new CompleteSaleCommand(
            new CartInput(PriceMode.Auto, [new CartLineInput(product, unit, qty)]), [new TenderInput("CASH", 112m * qty)])));

    [Fact]
    public async Task A_day_of_shifts_closes_and_the_z_reading_matches_the_grand_total_and_the_journal()
    {
        await _db.CreateBusinessAsync();
        await SignInAsync();
        var (item, pc) = await ItemAsync();

        (await Should.ThrowAsync<ValidationException>(() => SellAsync(item, pc))).Message.ShouldContain("Open a shift first");

        await OpenShiftAsync();
        await SellAsync(item, pc, 2);
        await SellAsync(item, pc);
        await Use<ShiftHandler, CashSlipResult>(h => h.CashMoveAsync(new CashMoveCommand(true, CashReason.ChangeFund, 200m, null), PaperWidth.Mm80));
        (await Use<ShiftHandler, ShiftStatus>(h => h.GetStatusAsync())).Open!.Expected.ShouldBe(1000m + 336m + 200m);
        (await Use<ReadingHandler, ZCheck>(h => h.CheckZAsync())).CanTake.ShouldBeFalse();

        var closed = await CloseExactAsync();
        closed.OverShort.ShouldBe(0m);
        await OpenShiftAsync(500m);
        await SellAsync(item, pc);
        var second = (await Use<ShiftHandler, ShiftStatus>(h => h.GetStatusAsync())).Open!;
        await Use<ShiftHandler, CloseShiftResult>(h => h.CloseAsync(new CloseShiftCommand(new CountInput(null, second.Expected - 20m), "Short change"),
            PaperWidth.Mm80));

        var z = await Use<ReadingHandler, ZResult>(h => h.TakeZAsync(PaperWidth.Mm80));
        z.ZCounter.ShouldBe(1);
        z.NetSales.ShouldBe(448m);
        var totals = await Use<EJournalHandler, TerminalTotalsView>(h => h.TotalsAsync());
        z.PresentGrandTotal.ShouldBe(totals.GrandTotal);

        var readings = await _db.WithDbAsync(db => db.Readings.ToListAsync());
        readings.Count(r => r.Type == ReadingType.X).ShouldBe(2);
        readings.Single(r => r.Type == ReadingType.Z).PreviousGrandTotal.Amount.ShouldBe(0m);
        (await _db.WithDbAsync(db => db.CashSessions.ToListAsync())).ShouldAllBe(s => s.Status == CashSessionStatus.Closed && s.ZReadingId == z.ReadingId);
        var journal = await _db.WithDbAsync(db => db.EJournal.Select(e => e.DocumentType).ToListAsync());
        journal.Count(t => t == DocumentTypes.XReading).ShouldBe(2);
        journal.Count(t => t == DocumentTypes.ZReading).ShouldBe(1);
        journal.Count(t => t == DocumentTypes.CashIn).ShouldBe(1);

        var again = await Use<ReadingHandler, ZCheck>(h => h.CheckZAsync());
        again.CanTake.ShouldBeFalse();
        var reprint = await Use<ReadingHandler, ReceiptDocument>(h => h.GetDocumentAsync(z.ReadingId, PaperWidth.Mm80, reprint: true));
        reprint.Lines.OfType<ReceiptTextLine>().ShouldContain(l => l.Text.Contains("REPRINT"));
    }

    [Fact]
    public async Task A_failed_close_or_z_writes_nothing_and_uses_no_number()
    {
        await _db.CreateBusinessAsync();
        await SignInAsync();
        var (item, pc) = await ItemAsync();
        await OpenShiftAsync();
        await SellAsync(item, pc);
        await _db.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER fail_readings BEFORE INSERT ON readings BEGIN SELECT RAISE(ABORT, 'disk full'); END;"));

        await Should.ThrowAsync<DbUpdateException>(CloseExactAsync);
        (await _db.WithDbAsync(db => db.CashSessions.SingleAsync())).Status.ShouldBe(CashSessionStatus.Open);
        (await _db.WithDbAsync(db => db.EJournal.CountAsync(e => e.DocumentType == DocumentTypes.XReading))).ShouldBe(0);

        await _db.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_readings"));
        await CloseExactAsync();
        await _db.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER fail_z BEFORE INSERT ON readings WHEN NEW.type = 'Z' BEGIN SELECT RAISE(ABORT, 'disk full'); END;"));

        await Should.ThrowAsync<DbUpdateException>(() => Use<ReadingHandler, ZResult>(h => h.TakeZAsync(PaperWidth.Mm80)));
        (await _db.WithDbAsync(db => db.Readings.CountAsync(r => r.Type == ReadingType.Z))).ShouldBe(0);
        (await _db.WithDbAsync(db => db.CashSessions.SingleAsync())).ZReadingId.ShouldBeNull();
        (await _db.WithDbAsync(db => db.DocumentSeries.CountAsync(s => s.Type == SeriesType.ZReading && s.LastNumber > 0))).ShouldBe(0);

        await _db.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_z"));
        (await Use<ReadingHandler, ZResult>(h => h.TakeZAsync(PaperWidth.Mm80))).ZCounter.ShouldBe(1);
    }

    [Fact]
    public async Task The_database_allows_only_one_open_shift_per_terminal()
    {
        await _db.CreateBusinessAsync();
        await SignInAsync();
        await OpenShiftAsync();
        await Should.ThrowAsync<ValidationException>(() => OpenShiftAsync());

        var open = await _db.WithDbAsync(db => db.CashSessions.AsNoTracking().SingleAsync());
        await Should.ThrowAsync<DbUpdateException>(() => _db.WithDbAsync(async db =>
        {
            db.CashSessions.Add(new CashSession(Guid.CreateVersion7(), open.TenantId, open.BranchId, open.DeviceId, open.Number + 1, open.OpenedBy,
                new Money(0), DateTimeOffset.UtcNow));
            return await db.SaveChangesAsync();
        }));
    }

    [Fact]
    public async Task Upgrading_a_sprint_06_database_numbers_old_totals_and_the_first_z_covers_old_sales()
    {
        await _db.CreateBusinessAsync();
        await SignInAsync();
        var (item, pc) = await ItemAsync();
        await OpenShiftAsync();
        await SellAsync(item, pc);
        await SellAsync(item, pc, 2);
        await _db.WithDbAsync(async db =>
        {
            await db.GetService<IMigrator>().MigrateAsync("20261212235905_S6_BirControls");
            await db.Database.ExecuteSqlRawAsync("DELETE FROM role_permissions WHERE permission_key LIKE 'cash.%' OR permission_key LIKE 'readings.%'");
            await db.Database.ExecuteSqlRawAsync("UPDATE app_settings SET value = '6' WHERE key = 'identity.permission_catalog_version'");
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

        (await _db.WithDbAsync(db => db.TerminalTotals.OrderBy(t => t.Sequence).Select(t => t.Sequence).ToListAsync())).ShouldBe([1L, 2L]);
        (await _db.WithDbAsync(db => db.CashSessions.CountAsync())).ShouldBe(0);
        await OpenShiftAsync();
        await CloseExactAsync();
        var z = await Use<ReadingHandler, ZResult>(h => h.TakeZAsync(PaperWidth.Mm80));
        z.NetSales.ShouldBe(336m);
        z.PresentGrandTotal.ShouldBe(336m);
    }

    [Fact]
    public async Task Closing_a_busy_shift_and_taking_the_z_for_a_busy_day_are_fast()
    {
        await _db.CreateBusinessAsync();
        await SignInAsync();
        var (item, pc) = await ItemAsync();

        await OpenShiftAsync();
        for (var i = 0; i < 500; i++)
            await SellAsync(item, pc);
        var watch = Stopwatch.StartNew();
        await CloseExactAsync();
        watch.Stop();
        watch.ElapsedMilliseconds.ShouldBeLessThan(1000, "closing a 500-sale shift");

        await OpenShiftAsync();
        for (var i = 0; i < 500; i++)
            await SellAsync(item, pc);
        await CloseExactAsync();

        watch.Restart();
        var z = await Use<ReadingHandler, ZResult>(h => h.TakeZAsync(PaperWidth.Mm80));
        watch.Stop();
        z.NetSales.ShouldBe(112_000m);
        watch.ElapsedMilliseconds.ShouldBeLessThan(1000, "a Z-reading over 1,000 sales");
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Backup;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Catalog;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Sales;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Infrastructure.Tests.Sqlite;

/// <summary>One-file backup, restore and transfer between devices (docs/SPRINT-09.md), on real encrypted databases.</summary>
public sealed class BackupPersistenceTests : IAsyncLifetime
{
    private const string Passphrase = "sari-sari-2026";
    private readonly List<LocalDatabase> _dbs = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var db in _dbs)
        {
            await db.DisposeAsync();
            LocalDatabase.DeleteDirectory(db.Directory);
        }
    }

    /// <summary>A device: its own folder and its own secure storage, like a separate phone or PC.</summary>
    private async Task<LocalDatabase> DeviceAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "upos-tests", Guid.NewGuid().ToString("N"));
        var db = await LocalDatabase.CreateAsync(dir, configure: s => s.AddSingleton(new SqliteDatabaseOptions
        {
            DatabasePath = Path.Combine(dir, "universalpos.db"),
            BackupKdfIterations = 10_000,
        }));
        _dbs.Add(db);
        return db;
    }

    private static async Task<T> InScopeAsync<T>(LocalDatabase db, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = db.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static Task SignInAsync(LocalDatabase db) => InScopeAsync(db, async sp =>
        await sp.GetRequiredService<SignInHandler>().SignInWithPinAsync(LocalDatabase.OwnerUsername, LocalDatabase.OwnerPin));

    private static async Task<Guid> ProductAsync(LocalDatabase db, string sku, string name, string barcode, decimal price)
    {
        var pc = await db.WithDbAsync(d => d.Units.Where(u => u.Code == "PC").Select(u => u.Id).SingleAsync());
        var vat = await db.WithDbAsync(d => d.TaxCategories.Where(t => t.Code == "VAT").Select(t => t.Id).SingleAsync());
        return await InScopeAsync(db, sp => sp.GetRequiredService<ProductManagementHandler>().CreateAsync(
            new CreateProductCommand(sku, name, null, ProductType.NonStock, pc, vat, null, null, false, barcode, price)));
    }

    private static async Task SellAsync(LocalDatabase db, Guid productId)
    {
        var pc = await db.WithDbAsync(d => d.Units.Where(u => u.Code == "PC").Select(u => u.Id).SingleAsync());
        await InScopeAsync(db, async sp =>
        {
            await TestShift.EnsureOpenAsync(sp);
            return await sp.GetRequiredService<CheckoutHandler>().CompleteAsync(new CompleteSaleCommand(
                new CartInput(PriceMode.Auto, [new CartLineInput(productId, pc, 1)]), [new TenderInput("CASH", 1000)]));
        });
    }

    private static async Task<byte[]> ExportAsync(LocalDatabase db, bool moveOut = false)
    {
        using var file = new MemoryStream();
        await InScopeAsync(db, sp => sp.GetRequiredService<BackupHandler>().ExportAsync(file, Passphrase, moveOut));
        return file.ToArray();
    }

    private static async Task<T> WithOpenedAsync<T>(LocalDatabase db, byte[] file, Func<IServiceProvider, IOpenedBackup, Task<T>> action,
        string passphrase = Passphrase)
    {
        await using var scope = db.Services.CreateAsyncScope();
        await using var opened = await scope.ServiceProvider.GetRequiredService<IBackupArchive>().OpenAsync(new MemoryStream(file), passphrase);
        return await action(scope.ServiceProvider, opened);
    }

    /// <summary>Stages the restore, re-opens the database (as the app does) and runs the last step.</summary>
    private static async Task<RestoreOutcome?> RestoreAsync(LocalDatabase db, byte[] file, StageRestoreCommand command)
    {
        await WithOpenedAsync(db, file, async (sp, opened) =>
        {
            await sp.GetRequiredService<BackupHandler>().StageRestoreAsync(opened, command);
            return 0;
        });
        db.Services.GetRequiredService<ICurrentSession>().End();
        await db.Services.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        return await InScopeAsync(db, sp => sp.GetRequiredService<PostRestoreHandler>().RunAsync("Counter 2", DevicePlatform.Android, "0.16.0"));
    }

    private static Task<long> InvoiceNumberAsync(LocalDatabase db, Guid deviceId) => db.WithDbAsync(d =>
        d.DocumentSeries.Where(s => s.DeviceId == deviceId && s.Type == SeriesType.Invoice).Select(s => s.LastNumber).SingleOrDefaultAsync());

    private static Task<string?> SettingAsync(LocalDatabase db, string key) =>
        db.WithDbAsync(d => d.AppSettings.Where(s => s.Key == key).Select(s => s.Value).SingleOrDefaultAsync());

    [Fact]
    public async Task A_backup_opens_only_with_its_passphrase_and_any_change_to_the_file_is_detected()
    {
        var one = await DeviceAsync();
        await one.CreateBusinessAsync();
        await SignInAsync(one);
        await ProductAsync(one, "COLA", "Cola can", "4800016644306", 25m);
        var file = await ExportAsync(one);

        var manifest = await WithOpenedAsync(one, file, (_, o) => Task.FromResult(o.Manifest));
        manifest.Kind.ShouldBe(BackupKind.Full);
        manifest.BusinessName.ShouldBe("Acme Mart");
        manifest.Products.ShouldBeGreaterThan(0);
        manifest.LastMigration.ShouldEndWith("_S39_ServiceStock");

        await Should.ThrowAsync<BackupPassphraseException>(() => WithOpenedAsync(one, file, (_, o) => Task.FromResult(0), "wrong-passphrase"));
        var tampered = (byte[])file.Clone();
        tampered[tampered.Length / 2] ^= 0x40;
        await Should.ThrowAsync<BackupPassphraseException>(() => WithOpenedAsync(one, tampered, (_, o) => Task.FromResult(0)));
        await Should.ThrowAsync<BackupPassphraseException>(() => WithOpenedAsync(one, file[..^20], (_, o) => Task.FromResult(0)));
        // Exact bytes of whole names: four letters in any case turn up in random encrypted bytes now and then.
        file.AsSpan().IndexOf("Acme Mart"u8).ShouldBe(-1);
        file.AsSpan().IndexOf("Cola can"u8).ShouldBe(-1);
    }

    [Fact]
    public async Task Move_file_restores_everything_on_a_new_device_and_the_old_device_becomes_read_only()
    {
        var one = await DeviceAsync();
        var created = await one.CreateBusinessAsync();
        await SignInAsync(one);
        await ProductAsync(one, "COLA", "Cola can", "4800016644306", 25m);
        var protectedId = await one.Services.GetRequiredService<UniversalPOS.Application.Abstractions.Security.IFieldProtector>()
            .ProtectAsync("SC-0001-2345");

        var file = await ExportAsync(one, moveOut: true);

        (await SettingAsync(one, AppSettingKeys.DeviceMovedAt)).ShouldNotBeNullOrEmpty();
        var denied = await Should.ThrowAsync<ForbiddenException>(() => ProductAsync(one, "TEA", "Tea", "4800016644313", 10m));
        denied.Message.ShouldContain("moved");

        var two = await DeviceAsync();
        var options = await WithOpenedAsync(two, file, (sp, o) => sp.GetRequiredService<BackupHandler>().InspectAsync(o));
        options.EverythingBlockedReason.ShouldBeNull();
        options.CopyBlockedReason.ShouldNotBeNull(); // a move file is restored as everything
        options.AsksForLastNumbers.ShouldBeFalse();

        var outcome = await RestoreAsync(two, file, new StageRestoreCommand(RestoreMode.Everything));

        outcome.ShouldNotBeNull().NewDeviceId.ShouldBeNull();
        (await SettingAsync(two, AppSettingKeys.CurrentDeviceId)).ShouldBe(created.DeviceId.ToString());
        (await SettingAsync(two, AppSettingKeys.DeviceMovedAt)).ShouldBeNullOrEmpty();
        (await two.WithDbAsync(d => d.Products.AnyAsync(p => p.Sku == "COLA"))).ShouldBeTrue();
        (await two.Services.GetRequiredService<UniversalPOS.Application.Abstractions.Security.IFieldProtector>()
            .UnprotectAsync(protectedId)).ShouldBe("SC-0001-2345"); // encrypted SC/PWD IDs stay readable
        await SignInAsync(two); // same users and PINs
        await ProductAsync(two, "TEA", "Tea", "4800016644313", 10m); // and it can work
        (await two.WithDbAsync(d => d.AuditLogs.AnyAsync(a => a.Action == "backup.restored"))).ShouldBeTrue();
        File.Exists(two.DatabasePath + ".restored.json").ShouldBeFalse();
    }

    [Fact]
    public async Task Move_file_needs_the_shift_closed()
    {
        var one = await DeviceAsync();
        await one.CreateBusinessAsync();
        await SignInAsync(one);
        await InScopeAsync(one, async sp => { await TestShift.EnsureOpenAsync(sp); return 0; });

        var ex = await Should.ThrowAsync<ValidationException>(() => ExportAsync(one, moveOut: true));
        ex.Message.ShouldContain("Close the shift");
        (await SettingAsync(one, AppSettingKeys.DeviceMovedAt)).ShouldBeNullOrEmpty();
    }

    [Fact]
    public async Task Restoring_a_full_backup_on_a_replacement_device_continues_after_the_last_printed_number()
    {
        var one = await DeviceAsync();
        var created = await one.CreateBusinessAsync();
        await SignInAsync(one);
        var cola = await ProductAsync(one, "COLA", "Cola can", "4800016644306", 25m);
        await SellAsync(one, cola);
        await SellAsync(one, cola);
        var file = await ExportAsync(one); // the backup knows invoice 2; the lost device printed up to 5

        var two = await DeviceAsync();
        var options = await WithOpenedAsync(two, file, (sp, o) => sp.GetRequiredService<BackupHandler>().InspectAsync(o));
        options.AsksForLastNumbers.ShouldBeTrue();
        await Should.ThrowAsync<ValidationException>(() => RestoreAsync(two, file, new StageRestoreCommand(RestoreMode.Everything, 5)));
        await Should.ThrowAsync<ValidationException>(() =>
            RestoreAsync(two, file, new StageRestoreCommand(RestoreMode.Everything, 1, ConfirmOldDeviceRetired: true)));

        var outcome = await RestoreAsync(two, file, new StageRestoreCommand(RestoreMode.Everything, 5, ConfirmOldDeviceRetired: true));

        outcome.ShouldNotBeNull().SkippedSalesNumbers.ShouldBe((3L, 5L));
        (await InvoiceNumberAsync(two, created.DeviceId)).ShouldBe(5);
        (await two.WithDbAsync(d => d.EJournal.AnyAsync(e => e.DocumentType == "GAP"))).ShouldBeTrue();
        await SignInAsync(two);
        await SellAsync(two, cola);
        (await InvoiceNumberAsync(two, created.DeviceId)).ShouldBe(6);
    }

    [Fact]
    public async Task An_older_backup_never_goes_back_over_numbers_this_device_already_issued()
    {
        var one = await DeviceAsync();
        await one.CreateBusinessAsync();
        await SignInAsync(one);
        var cola = await ProductAsync(one, "COLA", "Cola can", "4800016644306", 25m);
        var file = await ExportAsync(one);
        await SellAsync(one, cola);

        var options = await WithOpenedAsync(one, file, (sp, o) => sp.GetRequiredService<BackupHandler>().InspectAsync(o));

        options.EverythingBlockedReason.ShouldNotBeNull().ShouldContain("issued numbers after this backup");
        await Should.ThrowAsync<ValidationException>(() => WithOpenedAsync(one, file, async (sp, o) =>
        {
            await sp.GetRequiredService<BackupHandler>().StageRestoreAsync(o, new StageRestoreCommand(RestoreMode.Everything));
            return 0;
        }));
        File.Exists(one.DatabasePath + ".restore.json").ShouldBeFalse();
    }

    [Fact]
    public async Task Copy_master_data_makes_a_new_terminal_with_the_products_and_users_but_none_of_the_sales()
    {
        var one = await DeviceAsync();
        var created = await one.CreateBusinessAsync();
        await SignInAsync(one);
        var cola = await ProductAsync(one, "COLA", "Cola can", "4800016644306", 25m);
        await SellAsync(one, cola);
        await one.WithDbAsync(async d =>
        {
            d.AppSettings.Add(new() { Key = AppSettingKeys.KioskSetup, Value = "{}" });
            d.AppSettings.Add(new() { Key = AppSettingKeys.SelfOrderTill, Value = "{}" });
            return await d.SaveChangesAsync();
        });
        var file = await ExportAsync(one);

        var two = await DeviceAsync();
        var outcome = await RestoreAsync(two, file, new StageRestoreCommand(RestoreMode.CopyMasterData));
        (await SettingAsync(two, AppSettingKeys.KioskSetup)).ShouldBeNullOrEmpty(); // opens as a store, with no kiosks of the first till
        (await SettingAsync(two, AppSettingKeys.SelfOrderTill)).ShouldBeNullOrEmpty();

        var newDevice = outcome.ShouldNotBeNull().NewDeviceId.ShouldNotBeNull();
        newDevice.ShouldNotBe(created.DeviceId);
        (await SettingAsync(two, AppSettingKeys.CurrentDeviceId)).ShouldBe(newDevice.ToString());
        (await SettingAsync(two, AppSettingKeys.CurrentTenantId)).ShouldBe(created.TenantId.ToString());
        (await two.WithDbAsync(d => d.Products.AnyAsync(p => p.Sku == "COLA"))).ShouldBeTrue();
        (await two.WithDbAsync(d => d.Sales.CountAsync())).ShouldBe(0);
        (await two.WithDbAsync(d => d.DocumentSeries.CountAsync())).ShouldBe(0);
        (await two.WithDbAsync(d => d.EJournal.CountAsync())).ShouldBe(0);
        (await two.WithDbAsync(d => d.SyncOutbox.CountAsync())).ShouldBe(1); // only "device registered" for the new terminal
        (await two.WithDbAsync(d => d.StockBalances.ToListAsync())).ShouldAllBe(b => b.OnHand.Value == 0);

        await SignInAsync(two);
        await SellAsync(two, cola);
        (await InvoiceNumberAsync(two, newDevice)).ShouldBe(1); // its own series
    }

    [Fact]
    public async Task Another_business_can_only_import_products_and_existing_products_are_never_overwritten()
    {
        var one = await DeviceAsync();
        await one.CreateBusinessAsync();
        await SignInAsync(one);
        await ProductAsync(one, "COLA", "Cola can", "4800016644306", 25m);
        await ProductAsync(one, "SARDINES", "Sardines 155g", "4800024561237", 28m);
        await ProductAsync(one, "000777", "Pancit canton", "4800016600012", 15m);
        var file = await ExportAsync(one);

        var other = await DeviceAsync();
        await other.CreateBusinessAsync(); // a different business (new tenant)
        await SignInAsync(other);
        var mine = await ProductAsync(other, "MYCOLA", "My cola", "4800016644306", 30m); // same barcode as COLA
        await ProductAsync(other, "SARDINES", "Sardinas", "4800099999997", 27m); // same SKU

        var options = await WithOpenedAsync(other, file, (sp, o) => sp.GetRequiredService<BackupHandler>().InspectAsync(o));
        options.EverythingBlockedReason.ShouldNotBeNull().ShouldContain("another business");
        options.CopyBlockedReason.ShouldNotBeNull();
        options.ImportBlockedReason.ShouldBeNull();

        var result = await WithOpenedAsync(other, file, (sp, o) => sp.GetRequiredService<BackupHandler>().ImportProductsAsync(o));

        result.Errors.ShouldBeEmpty();
        result.Added.ShouldBeGreaterThanOrEqualTo(1);
        result.AlreadyThereNames.ShouldContain("Cola can");
        result.AlreadyThereNames.ShouldContain("Sardines 155g");
        var products = await other.WithDbAsync(d => d.Products.ToListAsync());
        products.ShouldContain(p => p.Sku == "000777" && p.Name == "Pancit canton");
        products.Single(p => p.Id == mine).Name.ShouldBe("My cola");
        products.Single(p => p.Sku == "SARDINES").Name.ShouldBe("Sardinas");
        products.ShouldNotContain(p => p.Sku == "COLA");
        (await other.WithDbAsync(d => d.Sales.CountAsync())).ShouldBe(0);

        var again = await WithOpenedAsync(other, file, (sp, o) => sp.GetRequiredService<BackupHandler>().ImportProductsAsync(o));
        again.Added.ShouldBe(0); // importing twice adds nothing
    }

    [Fact]
    public async Task Automatic_backup_runs_only_when_turned_on_with_a_passphrase()
    {
        var one = await DeviceAsync();
        await one.CreateBusinessAsync();
        await SignInAsync(one);
        using var file = new MemoryStream();

        (await InScopeAsync(one, sp => sp.GetRequiredService<BackupHandler>().WriteAutomaticAsync(file))).ShouldBeNull();
        await InScopeAsync(one, async sp =>
        {
            await sp.GetRequiredService<BackupHandler>().SetAutomaticAsync(true, Passphrase);
            return 0;
        });
        (await InScopeAsync(one, sp => sp.GetRequiredService<BackupHandler>().IsAutomaticDueAsync(TimeSpan.FromDays(1)))).ShouldBeTrue();

        var manifest = await InScopeAsync(one, sp => sp.GetRequiredService<BackupHandler>().WriteAutomaticAsync(file));

        manifest.ShouldNotBeNull().Kind.ShouldBe(BackupKind.Automatic);
        (await InScopeAsync(one, sp => sp.GetRequiredService<BackupHandler>().IsAutomaticDueAsync(TimeSpan.FromDays(1)))).ShouldBeFalse();
        (await WithOpenedAsync(one, file.ToArray(), (_, o) => Task.FromResult(o.Manifest.Kind))).ShouldBe(BackupKind.Automatic);
    }
}

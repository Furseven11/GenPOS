using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Abstractions.Hardware;
using UniversalPOS.Application.Cash;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Portal;
using UniversalPOS.Domain.Cash;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Identity;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Api.Tests;

/// <summary>The settings of each counter on the owner's portal (docs/SPRINT-40.md).</summary>
public sealed partial class DeviceToCloudTests
{
    /// <summary>A counter with a Bluetooth printer that was paired on it.</summary>
    private sealed class CounterHardware : ICounterHardwareSettings
    {
        private CounterPrinter _printer = new(CounterPrinterConnection.Bluetooth, null, 9100, "POS-58", 58, false);

        public int AutoSignInMilliseconds { get; set; } = 1500;

        public CounterPrinter GetPrinter() => _printer;

        public void SavePrinter(CounterPrinter printer) => _printer = printer;
    }

    private static readonly CounterSettings NoChange = new(null, null, null, null, null, null, null);

    private static Task<SecuritySettings> LockOfAsync(ServiceProvider till) => In(till, sp => sp.GetRequiredService<SecuritySettingsHandler>().GetAsync());

    private static Task<CashSettings> CashOfAsync(ServiceProvider till) => In(till, sp => sp.GetRequiredService<ShiftHandler>().GetSettingsAsync());

    private static Task ChangeCashAsync(ServiceProvider till, Func<CashSettings, CashSettings> change) => In(till, async sp =>
    {
        var handler = sp.GetRequiredService<ShiftHandler>();
        await handler.SaveSettingsAsync(new SaveCashSettingsCommand(change(await handler.GetSettingsAsync())));
    });

    private Task<IReadOnlyList<PortalCounter>> CountersAsync(Guid tenant) =>
        PortalAsync(tenant, (sp, actor) => sp.GetRequiredService<PortalCounterSettingsHandler>().ListAsync(actor));

    /// <summary>The owner opens one counter, changes one part and saves.</summary>
    private Task SaveCounterAsync(Guid tenant, string name, Func<CounterSettings, CounterSettings> change, params string[] also) => PortalAsync(tenant, async (sp, actor) =>
    {
        var handler = sp.GetRequiredService<PortalCounterSettingsHandler>();
        var all = await handler.ListAsync(actor);
        var counter = all.Single(c => c.Device.Name == name);
        await handler.SaveAsync(actor, counter.Device.Id, counter.RowVersion, change(counter.Settings!), all.Where(c => also.Contains(c.Device.Name)).Select(c => c.Device.Id).ToList());
        return true;
    });

    [Fact]
    public async Task Each_counter_sends_its_settings_and_takes_what_the_owner_saves_for_it_on_the_portal()
    {
        var (a, code, ids) = await LinkedBusinessAsync("CS");
        (await CountersAsync(ids.TenantId)).Single().Settings.ShouldBeNull(); // nothing sent yet
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncAllAsync(a, b);

        var start = await CountersAsync(ids.TenantId);
        start.Select(c => c.Device.Name).ShouldBe(["Counter 1", "Till ben"]);
        start.ShouldAllBe(c => c.Settings!.Printer!.Name == "POS-58" && c.Settings.SignIn!.AutoLockMinutes == 5 && !c.IsWaiting && c.RowVersion == 1);

        await SaveCounterAsync(ids.TenantId, "Counter 1", s => NoChange with { SignIn = s.SignIn! with { AutoLockMinutes = 12, AutoSignInMilliseconds = 0 } });
        await SaveCounterAsync(ids.TenantId, "Counter 1", s => NoChange with { Printer = s.Printer! with { Paper = 80, OpenDrawer = true } });
        await SyncAllAsync(a, b);

        (await LockOfAsync(a)).ShouldSatisfyAllConditions(s => s.AutoLockMinutes.ShouldBe(12), s => s.MaxFailedAttempts.ShouldBe(5));
        var hardware = a.GetRequiredService<ICounterHardwareSettings>();
        hardware.AutoSignInMilliseconds.ShouldBe(0);
        hardware.GetPrinter().ShouldBe(new CounterPrinter(CounterPrinterConnection.Bluetooth, null, 9100, "POS-58", 80, true));
        (await LockOfAsync(b)).AutoLockMinutes.ShouldBe(5); // the other counter keeps its own
        b.GetRequiredService<ICounterHardwareSettings>().GetPrinter().Paper.ShouldBe(58);
        (await CountersAsync(ids.TenantId)).ShouldAllBe(c => !c.IsWaiting);
        (await In(a, sp => sp.GetRequiredService<LocalDbContext>().AuditLogs.CountAsync(x => x.Action == "settings.counter_updated"))).ShouldBe(1); // both saves came at once

        // The same part for more counters at once.
        await SaveCounterAsync(ids.TenantId, "Till ben", s => NoChange with { Cash = s.Cash! with { StartingFund = 2500m, BlindCount = false } }, "Counter 1");
        await SyncAllAsync(a, b);
        foreach (var till in new[] { a, b })
        {
            (await CashOfAsync(till)).ShouldSatisfyAllConditions(s => s.DefaultStartingFund.ShouldBe(2500m), s => s.BlindCount.ShouldBeFalse());
        }

        // The other way: changed on the counter, the portal shows it.
        await ChangeCashAsync(b, s => s with { DefaultStartingFund = 800m });
        await SyncAllAsync(b, a);
        (await CountersAsync(ids.TenantId)).Select(c => c.Settings!.Cash!.StartingFund).ShouldBe([2500m, 800m]);
        (await CashOfAsync(a)).DefaultStartingFund.ShouldBe(2500m);

        // Nothing changed: nothing more is sent.
        var versions = (await CountersAsync(ids.TenantId)).Select(c => c.RowVersion).ToList();
        await SyncAllAsync(a, b);
        (await CountersAsync(ids.TenantId)).Select(c => c.RowVersion).ShouldBe(versions);
        (await CountersAsync((await LinkedBusinessAsync("CT")).Ids.TenantId)).Single().Settings.ShouldBeNull(); // another business sees its own only
    }

    [Fact]
    public async Task What_was_changed_on_an_offline_counter_stays_unless_the_owner_changed_the_same_part()
    {
        var (a, _, ids) = await LinkedBusinessAsync("CU");
        await SyncAllAsync(a);
        Internet(a, false);
        await ChangeCashAsync(a, s => s with { DefaultStartingFund = 777m });
        await SaveCounterAsync(ids.TenantId, "Counter 1", s => NoChange with { SignIn = s.SignIn! with { MinPinLength = 8 } });
        Internet(a, true);
        await SyncAllAsync(a);
        await SyncAllAsync(a);

        // Different parts: the counter's upload came too late, but its own change stays and is sent again.
        (await LockOfAsync(a)).MinPinLength.ShouldBe(8);
        (await CashOfAsync(a)).DefaultStartingFund.ShouldBe(777m);
        var both = (await CountersAsync(ids.TenantId)).Single().Settings!;
        both.SignIn!.MinPinLength.ShouldBe(8);
        both.Cash!.StartingFund.ShouldBe(777m);

        // The owner can put back what the counter changed.
        await SaveCounterAsync(ids.TenantId, "Counter 1", s => NoChange with { Cash = s.Cash! with { StartingFund = CashSettings.Default.DefaultStartingFund } });
        await SyncAllAsync(a);
        (await CashOfAsync(a)).DefaultStartingFund.ShouldBe(CashSettings.Default.DefaultStartingFund);

        Internet(a, false);
        await ChangeCashAsync(a, s => s with { DefaultStartingFund = 111m });
        await SaveCounterAsync(ids.TenantId, "Counter 1", s => NoChange with { Cash = s.Cash! with { StartingFund = 3000m } });
        Internet(a, true);
        await SyncAllAsync(a);
        await SyncAllAsync(a);
        (await CashOfAsync(a)).DefaultStartingFund.ShouldBe(3000m);
        (await CountersAsync(ids.TenantId)).Single().Settings!.Cash!.StartingFund.ShouldBe(3000m);
        var lost = await PortalAsync(ids.TenantId, (sp, actor) => sp.GetRequiredService<PortalPeopleHandler>().ConflictsAsync(actor));
        lost.ShouldContain(c => c.Kind == "Counter settings" && c.Record == "Counter 1");
    }

    [Fact]
    public async Task The_portal_refuses_an_old_page_a_wrong_value_and_a_printer_it_can_not_connect()
    {
        var (a, code, ids) = await LinkedBusinessAsync("CV");
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncAllAsync(a, b);
        Task Refused(Func<CounterSettings, CounterSettings> change, params string[] also) =>
            Should.ThrowAsync<PortalCatalogException>(() => SaveCounterAsync(ids.TenantId, "Counter 1", change, also));

        await Refused(s => NoChange with { SignIn = s.SignIn! with { AutoLockMinutes = 500 } });
        await Refused(s => NoChange with { Printer = s.Printer! with { Connection = CounterPrinterConnection.ThisPc } });
        await Refused(s => NoChange with { Printer = s.Printer! with { Paper = 80 } }, "Till ben");
        await Should.ThrowAsync<PortalCatalogException>(() => PortalAsync(ids.TenantId, async (sp, actor) =>
        {
            var handler = sp.GetRequiredService<PortalCounterSettingsHandler>();
            var counter = (await handler.ListAsync(actor))[0];
            await handler.SaveAsync(actor, counter.Device.Id, counter.RowVersion - 1, NoChange with { Cash = counter.Settings!.Cash! with { BlindCount = false } }, []);
            return true;
        }));
        (await CountersAsync(ids.TenantId)).ShouldAllBe(c => c.RowVersion == 1);
    }
}

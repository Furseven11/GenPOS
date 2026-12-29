using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.EServices;
using UniversalPOS.Application.Portal;
using UniversalPOS.Domain.EServices;
using UniversalPOS.Infrastructure.Sqlite.Persistence;

namespace UniversalPOS.Api.Tests;

/// <summary>Wallets, billers and fees set once on the portal for all counters (docs/SPRINT-31.md).</summary>
public sealed partial class DeviceToCloudTests
{
    private static Task<ServiceSettings> SetupOfAsync(ServiceProvider till) => In(till, sp => sp.GetRequiredService<ServiceHandler>().GetSettingsAsync());

    private static Task ChangeSetupAsync(ServiceProvider till, Func<ServiceSettings, ServiceSettings> change) => In(till, async sp =>
    {
        var handler = sp.GetRequiredService<ServiceHandler>();
        await handler.SaveSettingsAsync(new SaveServiceSettingsCommand(change(await handler.GetSettingsAsync())));
    });

    private Task<PortalServiceSetup> PortalSetupAsync(Guid tenant) =>
        PortalAsync(tenant, (sp, actor) => sp.GetRequiredService<PortalServiceSetupHandler>().GetAsync(actor));

    /// <summary>The page as it is, sent back with a change.</summary>
    private Task SaveSetupAsync(Guid tenant, Func<PortalServiceSetupInput, PortalServiceSetupInput> change) => PortalAsync(tenant, async (sp, actor) =>
    {
        var handler = sp.GetRequiredService<PortalServiceSetupHandler>();
        var v = await handler.GetAsync(actor);
        await handler.SaveAsync(actor, change(new PortalServiceSetupInput(v.Version, v.Settings.Wallets.Select(w => new PortalWalletInput(w.Code, w.Name, w.LowBalance, w.Active)).ToList(),
            v.Settings.Providers.Select(p => new PortalServiceInput(p.Code, p.Name, p.Kind, p.WalletCode, p.CommissionPercent, p.Active)).ToList(),
            v.Settings.Fees.Where(f => f.ProviderCode is null).ToList(), v.Settings.CashOutFeeDeducted, v.Settings.NameRequiredFrom)));
        return true;
    });

    private static ServiceFeeRule Flat(ServiceKind kind, decimal fee) => new(kind, null, fee, 0, 0, 0);

    private static ServiceSettings WithFee(ServiceSettings s, ServiceFeeRule fee) => s with { Fees = s.Fees.Select(f => f.Kind == fee.Kind ? fee : f).ToList() };

    [Fact]
    public async Task Counters_keep_their_own_setup_until_the_owner_saves_one_for_all_and_then_share_every_change()
    {
        var (a, code, ids) = await LinkedBusinessAsync("SW");
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await ChangeSetupAsync(a, s => s with { Wallets = [.. s.Wallets, new ServiceWalletSetting("GOTYME", "Store GoTyme", 500m)] });
        await ChangeSetupAsync(b, s => WithFee(s, Flat(ServiceKind.CashIn, 12m)));
        await SyncAllAsync(a, b);

        // Nothing is mixed yet, and the page starts from the newest with what only the other one has.
        (await SetupOfAsync(b)).Wallet("GOTYME").ShouldBeNull();
        (await SetupOfAsync(a)).FeeFor((await SetupOfAsync(a)).Provider("GCASH-IN")!, 100m).ShouldBe(10m);
        var start = await PortalSetupAsync(ids.TenantId);
        start.IsShared.ShouldBeFalse();
        start.StartFrom.ShouldBe("Till ben");
        start.OwnSetups.ShouldBe(2);
        start.OldCounters.Count.ShouldBe(2); // both say they have an older app
        start.Settings.Wallet("GOTYME").ShouldNotBeNull();
        start.Settings.FeeFor(start.Settings.Provider("GCASH-IN")!, 100m).ShouldBe(12m);

        await SaveSetupAsync(ids.TenantId, i => i with
        {
            Wallets = [.. i.Wallets, new PortalWalletInput(null, "Store ShopeePay", 300m, true)],
            Services = [.. i.Services, new PortalServiceInput(null, "BATELEC II", ServiceKind.Bills, "BILLS", 0, true)],
            Fees = i.Fees.Select(f => f.Kind == ServiceKind.CashIn ? new ServiceFeeRule(f.Kind, null, 0, 0, 0, 0, 1.5m, 10m) : f).ToList(),
        });
        await SyncAllAsync(a, b);
        foreach (var till in new[] { a, b })
        {
            var s = await SetupOfAsync(till);
            s.Wallets.Select(w => w.Name).ShouldBe(["Store GCash", "Store Maya", "Store bank / InstaPay", "Load wallet", "Bills payment app", "Store GoTyme", "Store ShopeePay"]);
            s.Provider("BATELECII")!.WalletCode.ShouldBe("BILLS");
            (await In(till, sp => sp.GetRequiredService<ServiceHandler>().QuoteAsync("GCASH-IN", 2000m))).ShouldSatisfyAllConditions(q => q.Fee.ShouldBe(30m), q => q.Collect.ShouldBe(2030m));
        }

        // The other way: changed on a counter, it reaches the portal and the other counter.
        await ChangeSetupAsync(b, s => s with { Providers = s.Providers.Select(p => p.Code == "GLOBE" ? p with { CommissionPercent = 5m } : p).ToList() });
        await SyncAllAsync(b, a);
        (await SetupOfAsync(a)).Provider("GLOBE")!.CommissionPercent.ShouldBe(5m);
        var shared = await PortalSetupAsync(ids.TenantId);
        shared.Version.ShouldBe(2);
        shared.Settings.Provider("GLOBE")!.CommissionPercent.ShouldBe(5m);

        // A counter added later has it from the start.
        var c = await JoinTillAsync(code, "MAIN", "cora");
        await SyncAllAsync(c);
        (await SetupOfAsync(c)).Wallet("STORESHOPEEPAY").ShouldNotBeNull();
        (await In(a, sp => sp.GetRequiredService<LocalDbContext>().BusinessSettings.CountAsync(x => x.Key == "services"))).ShouldBe(3); // each change is a new row
    }

    [Fact]
    public async Task A_change_made_offline_loses_against_the_portals_and_is_listed_as_a_lost_edit()
    {
        var (a, code, ids) = await LinkedBusinessAsync("SX");
        await SyncAllAsync(a);
        var b = await JoinTillAsync(code, "MAIN", "ben");
        await SyncAllAsync(a, b);
        Internet(b, false);
        await ChangeSetupAsync(b, s => WithFee(s, Flat(ServiceKind.Bills, 99m))); // before it ever heard of a shared setup, as an older app does

        await SaveSetupAsync(ids.TenantId, i => i with { Fees = i.Fees.Select(f => f.Kind == ServiceKind.Bills ? Flat(f.Kind, 15m) : f).ToList() });
        await SyncAllAsync(a);
        Internet(a, false);
        await ChangeSetupAsync(a, s => WithFee(s, Flat(ServiceKind.Bills, 77m)));
        await ChangeSetupAsync(a, s => WithFee(s, Flat(ServiceKind.CashIn, 77m)));
        await SaveSetupAsync(ids.TenantId, i => i with { Fees = i.Fees.Select(f => f.Kind == ServiceKind.Bills ? Flat(f.Kind, 20m) : f).ToList() });

        Internet(a, true);
        Internet(b, true);
        await SyncAllAsync(a, b);
        await SyncAllAsync(a, b);
        foreach (var till in new[] { a, b })
        {
            var s = await SetupOfAsync(till);
            s.FeeFor(s.Provider("MERALCO")!, 100m).ShouldBe(20m);
            s.FeeFor(s.Provider("GCASH-IN")!, 100m).ShouldBe(10m);
        }

        (await PortalSetupAsync(ids.TenantId)).Settings.Fees.Single(f => f.Kind == ServiceKind.Bills).BaseFee.ShouldBe(20m);
        var lost = await PortalAsync(ids.TenantId, (sp, actor) => sp.GetRequiredService<PortalPeopleHandler>().ConflictsAsync(actor));
        lost.Count.ShouldBe(3);
        lost.ShouldAllBe(c => c.Kind == "E-wallet setup" && c.Record == "Wallets & fees");
        (await PortalSetupAsync((await LinkedBusinessAsync("SY")).Ids.TenantId)).IsShared.ShouldBeFalse(); // another business sees nothing of it
    }
}

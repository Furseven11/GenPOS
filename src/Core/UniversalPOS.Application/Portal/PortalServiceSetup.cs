using System.Text.Json;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.EServices;
using UniversalPOS.Domain.EServices;
using UniversalPOS.Domain.Licensing;

namespace UniversalPOS.Application.Portal;

/// <param name="Version">Of the shared setup; 0 while every counter still has its own.</param>
/// <param name="StartFrom">The counter whose setup is shown while there is no shared one; null = the setup every counter starts with.</param>
/// <param name="OwnSetups">How many counters changed their own setup before it was shared.</param>
/// <param name="OldCounters">Counters with an app that doesn't take the shared setup yet.</param>
/// <param name="Bought">False: E-wallet and bills is not in the plan.</param>
public sealed record PortalServiceSetup(ServiceSettings Settings, long Version, string? StartFrom, DateTimeOffset? StartAt, int OwnSetups,
    IReadOnlyList<string> OldCounters, bool Bought)
{
    public bool IsShared => Version > 0;
}

/// <param name="Code">Null = a new wallet.</param>
public sealed record PortalWalletInput(string? Code, string? Name, decimal LowBalance, bool Active);

/// <param name="Code">Null = a new service. Its kind can't be changed afterwards.</param>
public sealed record PortalServiceInput(string? Code, string? Name, ServiceKind Kind, string? WalletCode, decimal CommissionPercent, bool Active);

/// <param name="Fees">The fee of each kind of service; a kind left out keeps the one it had.</param>
public sealed record PortalServiceSetupInput(long Version, IReadOnlyList<PortalWalletInput> Wallets, IReadOnlyList<PortalServiceInput> Services,
    IReadOnlyList<ServiceFeeRule> Fees, bool CashOutFeeDeducted, decimal NameRequiredFrom);

/// <summary>
/// The wallets, billers and fees of E-wallet and bills, set once for all counters (docs/SPRINT-31.md). Recording a cash-in, cash-out, load or bill stays on
/// the counter, where the cash is. Until the first save here nothing changes on any counter. Nothing is ever removed, only switched off: a wallet may hold
/// money, and old records name it.
/// </summary>
public sealed class PortalServiceSetupHandler(IPortalCatalogStore store, IPortalQueries queries, IPortalAuditLog audit, IClock clock, IAccountStore accounts)
{
    public const int MaxWallets = 30;
    public const int MaxServices = 200;

    /// <summary>The first app that shares the setup.</summary>
    public static readonly Version FirstSharing = new(0, 38, 0);

    private const string Changed = "The setup was changed on a counter while you were editing. Open this page again and redo your change.";

    public async Task<PortalServiceSetup> GetAsync(PortalActor actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var (settings, version, own) = await CurrentAsync(actor.TenantId, ct);
        var old = (await queries.DevicesAsync(actor.TenantId, ct)).Where(d => !d.IsBlocked && !Shares(d.AppVersion)).Select(d => d.Name).ToList();
        return new PortalServiceSetup(settings, version, own.FirstOrDefault()?.DeviceName, own.FirstOrDefault()?.At, own.Count, old, await BoughtAsync(actor, ct));
    }

    public async Task SaveAsync(PortalActor actor, PortalServiceSetupInput input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        await PortalPlan.EnsureCentralAsync(accounts, actor, ct);
        if (!await BoughtAsync(actor, ct))
        {
            throw new PortalCatalogException("E-wallet and bills is not in your plan.");
        }

        var (before, version, _) = await CurrentAsync(actor.TenantId, ct);
        if (version != input.Version)
        {
            throw new PortalCatalogException(Changed);
        }

        var after = PortalNewProductHandler.Rule(() =>
        {
            var made = Merge(before, input);
            made.Validate();
            return made;
        });
        Check(after);
        if (version > 0 && ServiceSetupSync.Same(before, after))
        {
            return;
        }

        var payload = JsonSerializer.Serialize(new ServiceSetupPayload(actor.TenantId, after, version + 1), ServiceSetupSync.Json);
        if (!await store.SaveAsync(actor.TenantId, actor.UserId, [new PortalMasterWrite(ServiceSetupSync.Kind, actor.TenantId, null, version, version + 1, payload)],
                clock.UtcNow, ct))
        {
            throw new PortalCatalogException(Changed);
        }

        await audit.WriteAsync(actor.TenantId, actor.UserId, "service_setup.saved", (version == 0 ? "First shared setup. " : string.Empty) + Differences(before, after), ct);
    }

    /// <summary>The shared setup; before there is one, the newest a counter has, with the wallets and services that only other counters have.</summary>
    private async Task<(ServiceSettings Settings, long Version, IReadOnlyList<PortalCounterSetup> Own)> CurrentAsync(Guid tenantId, CancellationToken ct)
    {
        if (await store.MasterAsync(tenantId, ServiceSetupSync.Kind, tenantId, ct) is { } record)
        {
            using var doc = JsonDocument.Parse(record.PayloadJson);
            return (ServiceSetupSync.Read(doc.RootElement) ?? throw new InvalidOperationException("The shared e-wallet setup can't be read."), record.RowVersion, []);
        }

        var own = new List<(PortalCounterSetup Counter, ServiceSettings Settings)>();
        foreach (var counter in await store.CounterSetupsAsync(tenantId, ct))
        {
            using var doc = JsonDocument.Parse(counter.PayloadJson);
            if (ServiceSetupSync.Read(doc.RootElement) is { } settings)
            {
                own.Add((counter, settings));
            }
        }

        return (own.Count == 0 ? ServiceSettings.Default : own.Skip(1).Aggregate(own[0].Settings, (all, next) => WithMissing(all, next.Settings)), 0,
            own.Select(o => o.Counter).ToList());
    }

    private static ServiceSettings WithMissing(ServiceSettings all, ServiceSettings other)
    {
        var services = other.Providers.Where(p => all.Provider(p.Code) is null).ToList();
        return all with
        {
            Wallets = [.. all.Wallets, .. other.Wallets.Where(w => all.Wallet(w.Code) is null)],
            Providers = [.. all.Providers, .. services],
            Fees = [.. all.Fees, .. other.Fees.Where(f => services.Any(p => string.Equals(p.Code, f.ProviderCode, StringComparison.OrdinalIgnoreCase)))],
        };
    }

    private static ServiceSettings Merge(ServiceSettings before, PortalServiceSetupInput input)
    {
        var wallets = before.Wallets.Select(w => input.Wallets.FirstOrDefault(i => Is(i.Code, w.Code)) is { } i
            ? w with { Name = Name(i.Name, "wallet"), LowBalance = i.LowBalance, Active = i.Active } : w).ToList();
        foreach (var i in input.Wallets.Where(i => i.Code is null))
        {
            var name = Name(i.Name, "wallet");
            wallets.Add(new ServiceWalletSetting(ServiceSettings.NewCode(name, wallets.Select(w => w.Code)), name, i.LowBalance));
        }

        var services = before.Providers.Select(p => input.Services.FirstOrDefault(i => Is(i.Code, p.Code)) is { } i
            ? p with { Name = Name(i.Name, "service"), WalletCode = i.WalletCode ?? p.WalletCode, CommissionPercent = p.Kind == ServiceKind.Load ? i.CommissionPercent : 0, Active = i.Active }
            : p).ToList();
        foreach (var i in input.Services.Where(i => i.Code is null))
        {
            var name = Name(i.Name, "service");
            services.Add(new EServiceProvider(ServiceSettings.NewCode(name, services.Select(p => p.Code)), name, i.Kind,
                i.WalletCode ?? throw new PortalCatalogException($"{name}: choose one of the wallets."), i.Kind == ServiceKind.Load ? i.CommissionPercent : 0));
        }

        if (wallets.Count > MaxWallets || services.Count > MaxServices)
        {
            throw new PortalCatalogException($"There can be up to {MaxWallets} wallets and {MaxServices} services.");
        }

        var changed = input.Fees.Where(f => f.ProviderCode is null).ToDictionary(f => f.Kind);
        var fees = before.Fees.Select(f => f.ProviderCode is null && changed.Remove(f.Kind, out var fee) ? fee : f).ToList();
        fees.AddRange(changed.Values.OrderBy(f => f.Kind));
        return before with { Wallets = wallets, Providers = services, Fees = fees, CashOutFeeDeducted = input.CashOutFeeDeducted, NameRequiredFrom = input.NameRequiredFrom };
    }

    /// <summary>What a counter could not work with, although each line is right by itself.</summary>
    private static void Check(ServiceSettings s)
    {
        if (s.Wallets.GroupBy(w => w.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } wallet)
        {
            throw new PortalCatalogException($"Two wallets are called {wallet.Key}. Give each its own name.");
        }

        if (s.Providers.Where(p => p.Active).GroupBy(p => (p.Kind, Name: p.Name.ToUpperInvariant())).FirstOrDefault(g => g.Count() > 1) is { } service)
        {
            throw new PortalCatalogException($"{ServiceSettings.KindName(service.Key.Kind)} has two services called {service.First().Name}. Give each its own name.");
        }

        if (s.Providers.FirstOrDefault(p => p.Active && s.Wallet(p.WalletCode) is { Active: false }) is { } stranded)
        {
            throw new PortalCatalogException(
                $"{ServiceSettings.KindName(stranded.Kind)}, {stranded.Name} uses {s.Wallet(stranded.WalletCode)!.Name}, which is switched off. Choose another wallet for it first, or switch it off.");
        }
    }

    /// <summary>For the audit log: which lines changed, and the new fees in full.</summary>
    private static string Differences(ServiceSettings before, ServiceSettings after)
    {
        var parts = after.Fees.Where(f => f.ProviderCode is null && !before.Fees.Contains(f)).Select(f => $"{ServiceSettings.KindName(f.Kind)} fee: {FeeText(f)}")
            .Concat(after.Wallets.Where(w => !before.Wallets.Contains(w)).Select(w => $"wallet {w.Name}{Off(w.Active)}, warn below {w.LowBalance:0.##}"))
            .Concat(after.Providers.Where(p => !before.Providers.Contains(p)).Select(p =>
                $"{ServiceSettings.KindName(p.Kind)} {p.Name}{Off(p.Active)}, {p.WalletCode}{(p.CommissionPercent > 0 ? $", {p.CommissionPercent:0.##}%" : string.Empty)}")).ToList();
        if (before.CashOutFeeDeducted != after.CashOutFeeDeducted)
        {
            parts.Add(after.CashOutFeeDeducted ? "cash-out fee from the cash given" : "cash-out fee on top");
        }

        if (before.NameRequiredFrom != after.NameRequiredFrom)
        {
            parts.Add($"name needed from {after.NameRequiredFrom:0.##}");
        }

        return parts.Count == 0 ? "No changes" : string.Join("; ", parts);

        static string Off(bool active) => active ? string.Empty : " (off)";
    }

    private static string FeeText(ServiceFeeRule f) => f.Percent > 0 ? $"{f.Percent:0.##}%, at least {f.Minimum:0.##}"
        : f.BaseFee == 0 && f.StepFee == 0 ? "none"
        : f.StepFee > 0 ? $"{f.BaseFee:0.##} up to {f.BaseUpTo:0.##}, then {f.StepFee:0.##} per {f.Step:0.##}" : $"{f.BaseFee:0.##}";

    private static string Name(string? typed, string what) =>
        typed?.Trim() is { Length: > 0 } name ? name : throw new PortalCatalogException($"Type a name for each {what}. To stop using one, switch it off.");

    private static bool Is(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool Shares(string? version) =>
        System.Version.TryParse((version ?? string.Empty).Split('-', '+', ' ')[0], out var v) && new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) >= FirstSharing;

    private async Task<bool> BoughtAsync(PortalActor actor, CancellationToken ct) =>
        (await accounts.ForTenantAsync(actor.TenantId, ct))?.Bought(PlanFeatures.EServices, clock.UtcNow) ?? true;
}

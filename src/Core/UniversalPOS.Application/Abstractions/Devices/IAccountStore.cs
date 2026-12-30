using UniversalPOS.Domain.Licensing;
using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.Application.Abstractions.Devices;

/// <summary>A plan as set on the server. Null limits mean no limit; null days mean no end date.</summary>
public sealed record PlanInfo(string Code, string Name, int? MaxStores, int? MaxDevices, IReadOnlyList<string> Features, int? DurationDays,
    int GraceDays, bool IsTrial)
{
    public bool Includes(string feature) => Features.Contains(PlanFeatures.Everything) || Features.Contains(feature);
}

/// <summary>An account and its plan. <see cref="TenantId"/> is null until its first device is linked.</summary>
public sealed record AccountInfo(Guid Id, Guid? TenantId, PlanInfo Plan, bool Suspended, string? OwnerEmail, DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt, DateTimeOffset? EndsAt, IReadOnlyList<AccountModule>? Modules = null,
    IReadOnlyList<string>? StoppedForAll = null)
{
    public IReadOnlyList<AccountModule> ModuleList => Modules ?? [];

    /// <summary>Switched off by the provider for every client for now (Sprint 17). What the client bought doesn't change.</summary>
    public bool IsStopped(string feature) => StoppedForAll?.Contains(feature) == true;

    /// <summary>What the account can use now: bought and not switched off for every client.</summary>
    public bool Includes(string feature, DateTimeOffset now) => !IsStopped(feature) && Bought(feature, now);

    /// <summary>What the account has: its own added or removed modules first, then its plan. Store selling is in every plan.</summary>
    public bool Bought(string feature, DateTimeOffset now) =>
        ModuleList.FirstOrDefault(m => m.Module == feature) is { } own && (!own.Included || own.IsActive(now))
            ? own.Included
            : feature == PlanFeatures.Store || Plan.Includes(feature);
}

/// <summary>A module added to an account on top of its plan, or taken out of it (Sprint 12).</summary>
/// <param name="EndsAt">An added module counts until then; null = no end.</param>
public sealed record AccountModule(string Module, bool Included, DateTimeOffset? EndsAt)
{
    public bool IsActive(DateTimeOffset now) => Included && (EndsAt is null || EndsAt > now);
}

/// <summary>A module the owner switched off for one store.</summary>
public sealed record StoreModuleOff(Guid BranchId, string Module);

public enum StartAccountResult
{
    Started,
    NotFound,
    Suspended,
    AlreadyStarted,

    /// <summary>A trial, and this app is too old to tell which device it is.</summary>
    DeviceUnknown,

    /// <summary>This device already had a trial.</summary>
    DeviceHadTrial,
}

/// <summary>Server side: accounts and plans (<c>platform.accounts</c>, <c>platform.plans</c>, Sprint 11).</summary>
public interface IAccountStore
{
    /// <summary>The account of a business, or null.</summary>
    Task<AccountInfo?> ForTenantAsync(Guid tenantId, CancellationToken cancellationToken = default);

    Task<AccountInfo?> GetAsync(Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Joins the account with the business its first device brings, inside the enrolment's transaction. A plan with an end
    /// date starts counting now.
    /// </summary>
    Task<StartAccountResult> StartAsync(Guid accountId, Guid tenantId, string? hardwareHash, DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PlanInfo>> PlansAsync(CancellationToken cancellationToken = default);

    /// <summary>Linked, not blocked devices of the business, without <paramref name="except"/>.</summary>
    Task<int> CountDevicesAsync(Guid tenantId, Guid? except, CancellationToken cancellationToken = default);

    /// <summary>Modules switched off per store (<c>platform.store_modules</c>, Sprint 12). A module without a row is on.</summary>
    Task<IReadOnlyList<StoreModuleOff>> StoreModulesOffAsync(Guid tenantId, CancellationToken cancellationToken = default);

    /// <summary>Modules the owner chose for one store on the portal: a row that is on. Not those that are on because nobody chose.</summary>
    Task<IReadOnlyList<string>> StoreModulesOnAsync(Guid tenantId, Guid branchId, CancellationToken cancellationToken = default);

    /// <summary>The services each branch chose on its counters (docs/SPRINT-39.md); a branch that is not listed was never asked and has all.</summary>
    Task<IReadOnlyDictionary<Guid, BusinessArea>> StoreServicesAsync(Guid tenantId, CancellationToken cancellationToken = default);

    /// <summary>Portal: switches modules on or off for one store of the business.</summary>
    Task SetStoreModulesAsync(Guid tenantId, Guid branchId, IReadOnlyDictionary<string, bool> modules, DateTimeOffset now,
        CancellationToken cancellationToken = default);

    /// <summary>Support login only: a new account for a business the server owner links with a code.</summary>
    Task CreateAsync(Guid accountId, string planCode, string? ownerEmail, DateTimeOffset now, CancellationToken cancellationToken = default);
}

/// <summary>Signs licences with the server's device-token key.</summary>
public interface ILicenceSigner
{
    Contracts.Devices.SignedLicence Sign(Contracts.Devices.LicencePayload payload);
}

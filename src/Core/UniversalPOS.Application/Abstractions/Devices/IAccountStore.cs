using UniversalPOS.Domain.Licensing;

namespace UniversalPOS.Application.Abstractions.Devices;

/// <summary>A plan as set on the server. Null limits mean no limit; null days mean no end date.</summary>
public sealed record PlanInfo(string Code, string Name, int? MaxStores, int? MaxDevices, IReadOnlyList<string> Features, int? DurationDays,
    int GraceDays, bool IsTrial)
{
    public bool Includes(string feature) => Features.Contains(PlanFeatures.Everything) || Features.Contains(feature);
}

/// <summary>An account and its plan. <see cref="TenantId"/> is null until its first device is linked.</summary>
public sealed record AccountInfo(Guid Id, Guid? TenantId, PlanInfo Plan, bool Suspended, string? OwnerEmail, DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt, DateTimeOffset? EndsAt);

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

    /// <summary>Support login only: a new account for a business the server owner links with a code.</summary>
    Task CreateAsync(Guid accountId, string planCode, string? ownerEmail, DateTimeOffset now, CancellationToken cancellationToken = default);
}

/// <summary>Signs licences with the server's device-token key.</summary>
public interface ILicenceSigner
{
    Contracts.Devices.SignedLicence Sign(Contracts.Devices.LicencePayload payload);
}

using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Application.Abstractions.Persistence;

public interface ITenantRepository
{
    Task<bool> AnyAsync(CancellationToken cancellationToken = default);

    Task<Tenant?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    void Add(Tenant tenant);
}

public interface IBusinessProfileRepository
{
    Task<BusinessProfile?> GetByTenantAsync(Guid tenantId, CancellationToken cancellationToken = default);

    void Add(BusinessProfile profile);
}

public interface IBranchRepository
{
    Task<Branch?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    void Add(Branch branch);
}

public interface IDeviceRepository
{
    Task<Device?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    void Add(Device device);
}

/// <summary>Device-local key/value settings (current tenant, branch, device...).</summary>
public interface IAppSettingsRepository
{
    Task<string?> GetAsync(string key, CancellationToken cancellationToken = default);

    Task SetAsync(string key, string value, CancellationToken cancellationToken = default);
}

public static class AppSettingKeys
{
    public const string CurrentTenantId = "current.tenant_id";
    public const string CurrentBranchId = "current.branch_id";
    public const string CurrentDeviceId = "current.device_id";
}

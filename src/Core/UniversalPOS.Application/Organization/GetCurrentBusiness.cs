using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;

namespace UniversalPOS.Application.Organization;

public sealed record CurrentBusinessSummary(
    Guid TenantId,
    string BusinessName,
    Guid BranchId,
    string BranchName,
    Guid DeviceId,
    int PendingOutboxCount,
    string TimeZone = UniversalPOS.Domain.Organization.BusinessProfile.DefaultTimeZone,
    string? CounterName = null);

/// <summary>What the Home page and the menu show: business, branch, counter (this device) and pending sync count.</summary>
public sealed class GetCurrentBusinessHandler(
    IAppSettingsRepository settings,
    ITenantRepository tenants,
    IBusinessProfileRepository profiles,
    IBranchRepository branches,
    IOutboxQueries outbox,
    IDeviceRepository devices)
{
    public async Task<CurrentBusinessSummary?> HandleAsync(CancellationToken cancellationToken = default)
    {
        var tenantId = await ReadIdAsync(AppSettingKeys.CurrentTenantId, cancellationToken);
        var branchId = await ReadIdAsync(AppSettingKeys.CurrentBranchId, cancellationToken);
        var deviceId = await ReadIdAsync(AppSettingKeys.CurrentDeviceId, cancellationToken);
        if (tenantId is null || branchId is null || deviceId is null)
        {
            return null;
        }

        var tenant = await tenants.GetAsync(tenantId.Value, cancellationToken);
        var branch = await branches.GetAsync(branchId.Value, cancellationToken);
        if (tenant is null || branch is null)
        {
            return null;
        }

        var profile = await profiles.GetByTenantAsync(tenant.Id, cancellationToken);
        var pending = await outbox.CountPendingAsync(cancellationToken);

        return new CurrentBusinessSummary(
            tenant.Id, profile?.DisplayName ?? tenant.Name, branch.Id, branch.Name, deviceId.Value, pending, branch.TimeZone,
            (await devices.GetAsync(deviceId.Value, cancellationToken))?.DeviceName);
    }

    private async Task<Guid?> ReadIdAsync(string key, CancellationToken ct) =>
        Guid.TryParse(await settings.GetAsync(key, ct), out var id) ? id : null;
}

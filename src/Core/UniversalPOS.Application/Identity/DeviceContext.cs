using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Common;

namespace UniversalPOS.Application.Identity;

/// <summary>The business, store and device this installation belongs to.</summary>
public sealed record DeviceContext(Guid TenantId, Guid BranchId, Guid DeviceId);

public sealed class DeviceContextReader(IAppSettingsRepository settings)
{
    public async Task<DeviceContext?> GetAsync(CancellationToken cancellationToken = default)
    {
        var tenant = await ReadAsync(AppSettingKeys.CurrentTenantId, cancellationToken);
        var branch = await ReadAsync(AppSettingKeys.CurrentBranchId, cancellationToken);
        var device = await ReadAsync(AppSettingKeys.CurrentDeviceId, cancellationToken);
        return tenant is null || branch is null || device is null ? null : new(tenant.Value, branch.Value, device.Value);
    }

    public async Task<DeviceContext> GetRequiredAsync(CancellationToken cancellationToken = default) =>
        await GetAsync(cancellationToken) ?? throw new ValidationException("This device has not been set up yet.");

    private async Task<Guid?> ReadAsync(string key, CancellationToken ct) =>
        Guid.TryParse(await settings.GetAsync(key, ct), out var id) ? id : null;
}

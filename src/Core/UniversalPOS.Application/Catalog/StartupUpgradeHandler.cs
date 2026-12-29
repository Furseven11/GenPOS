using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Catalog;

/// <summary>
/// Runs at every app start, after migrations. Brings data from an older version up to date: seeds the catalog
/// configuration and grants permissions introduced since (to the system roles whose defaults include them, once).
/// Does nothing when everything is current.
/// </summary>
public sealed class StartupUpgradeHandler(
    DeviceContextReader deviceContext,
    IAppSettingsRepository appSettings,
    IUserRepository users,
    IRoleRepository roles,
    IDeviceRepository devices,
    CatalogSeeder catalogSeeder,
    IUnitOfWork unitOfWork,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    IClock clock)
{
    public const string PermissionCatalogVersionKey = "identity.permission_catalog_version";

    /// <param name="appVersion">The running app's version: kept on this device's record, which linking and uploads report.</param>
    public async Task RunAsync(string? appVersion = null, CancellationToken cancellationToken = default)
    {
        var context = await deviceContext.GetAsync(cancellationToken);
        if (context is null)
        {
            return;
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            var now = clock.UtcNow;
            if (!string.IsNullOrWhiteSpace(appVersion) && await devices.GetAsync(context.DeviceId, ct) is { } device
                && device.AppVersion != appVersion)
            {
                await auditLog.AppendAsync(new AuditEntry("app.updated", "device", context.DeviceId, context.TenantId, context.BranchId, context.DeviceId,
                    NewValues: AuditJson.Of(new { from = device.AppVersion, to = appVersion })), ct);
                device.RecordSeen(appVersion, now); // was stuck at the version the business was created with
            }

            await catalogSeeder.EnsureAsync(context.TenantId, now, ct);

            // Roles exist only once the first user has been created; until then there is nothing to upgrade.
            if (!await users.AnyAsync(context.TenantId, ct))
            {
                return;
            }

            var stored = int.TryParse(await appSettings.GetAsync(PermissionCatalogVersionKey, ct), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var v) ? v : 1;
            if (stored >= Permissions.CatalogVersion)
            {
                return;
            }

            var newKeys = Permissions.All.Where(p => p.Since > stored).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var role in await roles.ListAsync(context.TenantId, ct))
            {
                if (!role.IsSystem || role.IsOwner)
                {
                    continue;
                }

                var defaults = SystemRoles.Defaults.FirstOrDefault(d => d.Code == role.Code).Permissions ?? [];
                var grant = defaults.Where(newKeys.Contains).Except(role.PermissionKeys).ToList();
                if (grant.Count == 0)
                {
                    continue;
                }

                role.SetPermissions(role.PermissionKeys.Concat(grant), now);
                await outbox.EnqueueAsync(SyncEventTypes.RoleUpdated, "role", role.Id, RoleManagementHandler.Payload(role), ct);
                await auditLog.AppendAsync(new AuditEntry("role.permissions_upgraded", "role", role.Id, context.TenantId,
                    context.BranchId, context.DeviceId, null, null, AuditJson.Of(new { granted = grant, version = Permissions.CatalogVersion })), ct);
            }

            await appSettings.SetAsync(PermissionCatalogVersionKey, Permissions.CatalogVersion.ToString(CultureInfo.InvariantCulture), ct);
        }, cancellationToken);
    }
}

using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Security;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Identity;

/// <summary>An Owner of the business, as downloaded from the cloud.</summary>
public sealed record JoinedOwner(Guid UserId, string DisplayName, string Username);

public sealed record SetOwnerCredentialsCommand(Guid UserId, string Pin, string Password);

/// <summary>
/// First set-up of a device that joined with a device code (0.28.0): the Owner's own account is downloaded and the Owner only
/// chooses a PIN and password for this device. PINs and passwords never leave a device, so they can't be downloaded. The proof
/// that the person is the Owner is the device code: only the Owner's portal sign-in (with 2FA) makes one, and it works once.
/// </summary>
public sealed class JoinedOwnerHandler(
    DeviceContextReader deviceContext,
    FirstUserHandler firstUser,
    IdentitySeeder seeder,
    Catalog.CatalogSeeder catalogSeeder,
    IUserRepository users,
    IRoleRepository roles,
    ISecuritySettingsRepository securitySettings,
    IAppSettingsRepository appSettings,
    ISyncService sync,
    ICredentialHasher hasher,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    IClock clock)
{
    /// <summary>Downloads the business's people and returns its active Owners, first one first. Empty when the cloud has none.</summary>
    public async Task<IReadOnlyList<JoinedOwner>> LoadAsync(CancellationToken cancellationToken = default)
    {
        var context = await deviceContext.GetRequiredAsync(cancellationToken);
        await PrepareAsync(context.TenantId, cancellationToken);
        var result = await sync.DownloadAsync(cancellationToken);

        var owners = await OwnersAsync(context.TenantId, cancellationToken);
        return owners.Count == 0 && result.Error is { } error
            ? throw new ValidationException($"The owner's details could not be downloaded. Check the internet connection and try again. ({error})")
            : owners.Select(u => new JoinedOwner(u.Id, u.DisplayName, u.Username)).ToList();
    }

    /// <summary>Gives the Owner a PIN and password on this device. Works once, before anyone has signed in here.</summary>
    public async Task SetCredentialsAsync(SetOwnerCredentialsCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var context = await deviceContext.GetRequiredAsync(cancellationToken);
        var settings = await securitySettings.GetAsync(context.TenantId, cancellationToken);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            if (!await firstUser.IsJoinedDeviceAsync(ct) || !await firstUser.NeedsFirstUserAsync(context.TenantId, ct))
            {
                throw new ValidationException("This device is already set up. Sign in instead.");
            }

            var owner = (await OwnersAsync(context.TenantId, ct)).FirstOrDefault(u => u.Id == command.UserId)
                        ?? throw new ValidationException("Only the owner can set up this device.");
            try
            {
                settings.ValidatePin(command.Pin);
                SecuritySettings.ValidatePassword(command.Password);
            }
            catch (DomainException ex)
            {
                throw new ValidationException(ex.Message, ex);
            }

            owner.SetDeviceCredentials(hasher.Hash(command.Pin), hasher.Hash(command.Password));
            await auditLog.AppendAsync(new AuditEntry("user.owner_set_up_on_device", "user", owner.Id, context.TenantId, context.BranchId,
                context.DeviceId, owner.Id, NewValues: AuditJson.Of(new { owner.Username, owner.DisplayName })), ct);
        }, cancellationToken);
    }

    /// <summary>
    /// A device that joined with an app before 0.28.0 may have downloaded records before its built-in roles and lists existed, and
    /// left some out. Put those in place and download from the start; records that are already here are skipped.
    /// </summary>
    private async Task PrepareAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var existing = await roles.ListAsync(tenantId, cancellationToken);
        if (SystemRoles.Defaults.All(d => existing.Any(r => r.Code == d.Code && r.IsSystem)))
        {
            return;
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            var now = clock.UtcNow;
            await seeder.EnsureAsync(tenantId, now, null, ct);
            await catalogSeeder.EnsureAsync(tenantId, now, ct);
            await appSettings.SetAsync(AppSettingKeys.SyncPullCursor, "0", ct);
        }, cancellationToken);
    }

    private async Task<List<User>> OwnersAsync(Guid tenantId, CancellationToken ct)
    {
        var ownerRoles = (await roles.ListAsync(tenantId, ct)).Where(r => r.IsOwner).Select(r => r.Id).ToHashSet();
        return (await users.ListAsync(tenantId, ct))
            .Where(u => u.IsActive && u.RoleAssignments.Any(a => ownerRoles.Contains(a.RoleId)))
            .OrderBy(u => u.CreatedAt)
            .ToList();
    }
}

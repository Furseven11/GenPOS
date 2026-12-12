using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Common;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Application.Organization;

/// <summary>"Start offline": create the business, its first branch and this device locally.</summary>
public sealed record CreateLocalBusinessCommand(
    string BusinessCode,
    string LegalName,
    string? TradeName,
    string BranchCode,
    string BranchName,
    string? BranchAddress,
    string DeviceName,
    DevicePlatform Platform,
    string AppVersion,
    FirstUserInput Owner);

public sealed record CreateLocalBusinessResult(Guid TenantId, Guid BusinessProfileId, Guid BranchId, Guid DeviceId, Guid OwnerUserId);

public sealed partial class CreateLocalBusinessHandler(
    IUnitOfWork unitOfWork,
    ITenantRepository tenants,
    IBusinessProfileRepository profiles,
    IBranchRepository branches,
    IDeviceRepository devices,
    IAppSettingsRepository settings,
    IOutboxWriter outbox,
    IAuditLog auditLog,
    FirstUserHandler firstUser,
    IIdGenerator ids,
    IClock clock,
    ILogger<CreateLocalBusinessHandler> logger)
{
    public async Task<CreateLocalBusinessResult> HandleAsync(
        CreateLocalBusinessCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Owner);

        CreateLocalBusinessResult? result = null;

        await unitOfWork.ExecuteAsync(async ct =>
        {
            if (await tenants.AnyAsync(ct))
            {
                throw new ValidationException("A business already exists on this device.");
            }

            var now = clock.UtcNow;
            Tenant tenant;
            BusinessProfile profile;
            Branch branch;
            Device device;
            try
            {
                tenant = new Tenant(ids.NewId(), command.BusinessCode, command.TradeName ?? command.LegalName, now);
                profile = new BusinessProfile(ids.NewId(), tenant.Id, command.LegalName, command.TradeName, null, now);
                branch = new Branch(ids.NewId(), tenant.Id, command.BranchCode, command.BranchName, command.BranchAddress, now);
                device = new Device(ids.NewId(), branch, command.DeviceName, command.Platform, command.AppVersion, now);
            }
            catch (DomainException ex)
            {
                throw new ValidationException(ex.Message, ex);
            }

            tenants.Add(tenant);
            profiles.Add(profile);
            branches.Add(branch);
            devices.Add(device);

            await settings.SetAsync(AppSettingKeys.CurrentTenantId, tenant.Id.ToString(), ct);
            await settings.SetAsync(AppSettingKeys.CurrentBranchId, branch.Id.ToString(), ct);
            await settings.SetAsync(AppSettingKeys.CurrentDeviceId, device.Id.ToString(), ct);

            await outbox.EnqueueAsync(SyncEventTypes.TenantCreated, "tenant", tenant.Id,
                new { tenant.Id, tenant.Code, tenant.Name, tenant.CreatedAt }, ct);
            await outbox.EnqueueAsync(SyncEventTypes.BusinessProfileCreated, "business_profile", profile.Id,
                new
                {
                    profile.Id,
                    profile.TenantId,
                    profile.LegalName,
                    profile.TradeName,
                    profile.CurrencyCode,
                    profile.TimeZone,
                    profile.CreatedAt,
                }, ct);
            await outbox.EnqueueAsync(SyncEventTypes.BranchCreated, "branch", branch.Id,
                new { branch.Id, branch.TenantId, branch.Code, branch.Name, branch.Address, branch.TimeZone, branch.CreatedAt }, ct);
            await outbox.EnqueueAsync(SyncEventTypes.DeviceRegistered, "device", device.Id,
                new
                {
                    device.Id,
                    device.TenantId,
                    device.BranchId,
                    device.DeviceName,
                    Platform = device.Platform.ToString(),
                    device.AppVersion,
                    device.CreatedAt,
                }, ct);

            await auditLog.AppendAsync(new AuditEntry(
                "business.created_offline", "tenant", tenant.Id, tenant.Id, branch.Id, device.Id,
                NewValues: $$"""{"code":"{{tenant.Code}}","branch":"{{branch.Code}}"}"""), ct);

            // The Owner, system roles and default security settings are created in the same transaction.
            var ownerId = await firstUser.CreateFirstUserCoreAsync(tenant.Id, branch.Id, device.Id, [branch.Id], command.Owner,
                asBranchAdmin: false, ct);

            result = new CreateLocalBusinessResult(tenant.Id, profile.Id, branch.Id, device.Id, ownerId);
        }, cancellationToken);

        LogCreated(logger, result!.TenantId, result.BranchId);
        return result;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Local business {TenantId} created with branch {BranchId}")]
    private static partial void LogCreated(ILogger logger, Guid tenantId, Guid branchId);
}

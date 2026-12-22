using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Devices;
using UniversalPOS.Contracts.Devices;

namespace UniversalPOS.Application.Licensing;

/// <summary>Server side: the signed licence of a device (<c>GET /api/devices/licence</c> and with the enrolment).</summary>
public sealed class DeviceLicenceIssuer(IAccountStore accounts, ILicenceSigner signer, IClock clock)
{
    public async Task<SignedLicence> IssueAsync(Guid deviceId, Guid tenantId, CancellationToken cancellationToken = default)
    {
        var account = await accounts.ForTenantAsync(tenantId, cancellationToken)
                      ?? throw new CloudRequestException(DeviceProblemTypes.Conflict, 409, "This business has no account. Contact support.");
        var plan = account.Plan;
        return signer.Sign(new LicencePayload(deviceId, tenantId, plan.Code, plan.Name, plan.Features, plan.MaxStores, plan.MaxDevices,
            account.Suspended, account.EndsAt, plan.GraceDays, clock.UtcNow));
    }
}

/// <summary>Server side: plan limits when a device is added.</summary>
public static class PlanLimits
{
    public static async Task EnsureRoomForDeviceAsync(IAccountStore accounts, Guid tenantId, Guid? device, CancellationToken cancellationToken)
    {
        var account = await accounts.ForTenantAsync(tenantId, cancellationToken);
        if (account is { Suspended: true })
        {
            throw new CloudRequestException(DeviceProblemTypes.PlanLimit, 409, "This account is suspended. Contact support to add a device.");
        }

        if (account?.Plan.MaxDevices is { } max && await accounts.CountDevicesAsync(tenantId, device, cancellationToken) >= max)
        {
            throw new CloudRequestException(DeviceProblemTypes.PlanLimit, 409,
                $"The {account.Plan.Name} plan is for {max} {(max == 1 ? "device" : "devices")}. Block one you no longer use, or ask for a bigger plan.");
        }
    }
}

using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Licensing;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Application.Devices;

/// <summary>
/// Server side of <c>POST /api/devices/code</c> (docs/SPRINT-45.md): which business and branch a device code is for. It tells the holder of a
/// valid code only what joining with it would tell, and uses nothing up. An unknown code gets the same answer as a used one.
/// </summary>
public sealed class CheckDeviceCodeHandler(ICloudDeviceStore store, ITenantScope tenantScope, IAccountStore accounts, IClock clock)
{
    public async Task<CheckDeviceCodeResponse> HandleAsync(CheckDeviceCodeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var hash = CloudSecrets.Hash(DeviceSigning.NormalizeCode(request.ActivationCode));
        tenantScope.PresentCode(hash);
        var code = await store.FindActivationCodeAsync(hash, cancellationToken);
        if (code is null || code.UsedAt is not null)
        {
            throw new CloudRequestException(DeviceProblemTypes.CodeInvalid, 400, "This counter code is not valid or was already used.");
        }

        if (code.IsExpired(clock.UtcNow))
        {
            throw new CloudRequestException(DeviceProblemTypes.CodeExpired, 400, "This counter code has expired. Create a new one.");
        }

        if (code.Kind != ActivationCodeKind.JoinBranch)
        {
            throw new CloudRequestException(DeviceProblemTypes.CodeInvalid, 400,
                "This is a Link business code. It is for uploading this device's own business: type it under Cloud account instead.");
        }

        tenantScope.Enter(code.TenantId!.Value);
        var tenant = await store.GetTenantAsync(code.TenantId.Value, cancellationToken);
        var branch = await store.GetBranchAsync(code.BranchId!.Value, cancellationToken);
        if (tenant is null || branch is not { Status: BranchStatus.Active })
        {
            throw new CloudRequestException(DeviceProblemTypes.Conflict, 409, "The branch of this code is closed.");
        }

        string? noRoom = null;
        try
        {
            await PlanLimits.EnsureRoomForDeviceAsync(accounts, tenant.Id, null, cancellationToken);
        }
        catch (CloudRequestException ex) when (ex.ProblemType == DeviceProblemTypes.PlanLimit)
        {
            noRoom = ex.Message;
        }

        return new CheckDeviceCodeResponse(tenant.Id, tenant.Name, branch.Id, branch.Name, noRoom);
    }
}

/// <summary>
/// Server side of <c>POST /api/devices/leave</c> (docs/SPRINT-45.md): a device ends its own place in its account. Its records stay.
/// The old account is never told which account the device goes to.
/// </summary>
public sealed partial class LeaveAccountHandler(ICloudDeviceStore store, IClock clock, ILogger<LeaveAccountHandler> logger)
{
    /// <summary>Kept with the old counter, so the portal can say "Reset" instead of "Blocked".</summary>
    public const string ResetReason = "reset on the device";

    public async Task HandleAsync(Guid deviceId, bool reset, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        await store.ExecuteAsync(async ct =>
        {
            var credential = await store.GetCredentialAsync(deviceId, ct)
                             ?? throw new CloudRequestException(DeviceProblemTypes.TokenInvalid, 401, "This device is not enrolled.");
            credential.Revoke(reset ? ResetReason : MoveDeviceHandler.MovedReason + "another account", now);
            await store.RevokeRefreshTokensAsync(deviceId, null, now, ct);
        }, cancellationToken);
        LogLeft(logger, deviceId, reset);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {DeviceId} left its account (reset: {Reset})")]
    private static partial void LogLeft(ILogger logger, Guid deviceId, bool reset);
}

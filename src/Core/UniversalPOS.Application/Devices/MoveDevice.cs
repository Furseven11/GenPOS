using Microsoft.Extensions.Logging;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Domain.Devices;
using UniversalPOS.Domain.Organization;

namespace UniversalPOS.Application.Devices;

/// <summary>
/// Server side of <c>POST /api/devices/move</c> (docs/SPRINT-30.md): a device asks which branch a code is for, then leaves its
/// present branch. Its records stay with that branch; it comes back as a new counter by joining with the code.
/// </summary>
public sealed partial class MoveDeviceHandler(ICloudDeviceStore store, IClock clock, ILogger<MoveDeviceHandler> logger)
{
    /// <summary>Starts the reason kept with the old counter, so the portal can say "Moved" instead of "Blocked".</summary>
    public const string MovedReason = "moved to ";

    public async Task<MoveDeviceResponse> HandleAsync(Guid deviceId, Guid tenantId, Guid branchId, MoveDeviceRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = clock.UtcNow;
        var code = await store.FindActivationCodeAsync(CloudSecrets.Hash(DeviceSigning.NormalizeCode(request.ActivationCode)), cancellationToken);
        if (code is null || code.UsedAt is not null || code.Kind != ActivationCodeKind.JoinBranch || code.TenantId != tenantId)
        {
            throw new CloudRequestException(DeviceProblemTypes.CodeInvalid, 400, "This device code is not valid or was already used.");
        }

        if (code.IsExpired(now))
        {
            throw new CloudRequestException(DeviceProblemTypes.CodeExpired, 400, "This device code has expired. Create a new one.");
        }

        var branch = await store.GetBranchAsync(code.BranchId!.Value, cancellationToken);
        if (branch is not { Status: BranchStatus.Active })
        {
            throw new CloudRequestException(DeviceProblemTypes.Conflict, 409, "The branch of this code is closed.");
        }

        if (branch.Id == branchId)
        {
            throw new CloudRequestException(DeviceProblemTypes.Conflict, 409, $"This device is already in {branch.Name}. Make a code for the other branch.");
        }

        if (request.Leave)
        {
            await store.ExecuteAsync(async ct =>
            {
                var credential = await store.GetCredentialAsync(deviceId, ct)
                                 ?? throw new CloudRequestException(DeviceProblemTypes.TokenInvalid, 401, "This device is not enrolled.");
                credential.Revoke(MovedReason + branch.Name, now);
                await store.RevokeRefreshTokensAsync(deviceId, null, now, ct);
            }, cancellationToken);
            LogLeft(logger, deviceId, branchId, branch.Id);
        }

        return new MoveDeviceResponse(branch.Code, branch.Name);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {DeviceId} left branch {From} for {To}")]
    private static partial void LogLeft(ILogger logger, Guid deviceId, Guid from, Guid to);
}

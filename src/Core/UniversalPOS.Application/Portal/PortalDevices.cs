using UniversalPOS.Application.Abstractions.Portal;
using UniversalPOS.Application.Devices;
using UniversalPOS.Domain.Devices;

namespace UniversalPOS.Application.Portal;

/// <summary>
/// Portal device control (Sprint 10 Step 2): list, block a lost device, make a code for a new device of one of the
/// owner's stores, and retry parked records. Every action checks the device or store belongs to the actor's business
/// and is written to the portal audit log.
/// </summary>
public sealed class PortalDevicesHandler(
    IPortalQueries queries,
    RevokeDeviceHandler revoke,
    CreateActivationCodeHandler codes,
    IPortalAuditLog audit)
{
    public Task<IReadOnlyList<PortalDevice>> ListAsync(PortalActor actor, CancellationToken cancellationToken = default) =>
        queries.DevicesAsync(actor.TenantId, cancellationToken);

    public Task<IReadOnlyList<PortalParkedRecord>> ParkedAsync(PortalActor actor, CancellationToken cancellationToken = default) =>
        queries.ParkedAsync(actor.TenantId, 200, cancellationToken);

    /// <summary>Blocks the device: its tokens are revoked, so its next contact is refused. Data on the device stays.</summary>
    public async Task<PortalDevice> BlockAsync(PortalActor actor, Guid deviceId, string? reason, CancellationToken cancellationToken = default)
    {
        var device = (await queries.DevicesAsync(actor.TenantId, cancellationToken)).FirstOrDefault(d => d.Id == deviceId)
                     ?? throw new PortalNotFoundException("That counter is not in your business.");
        if (device.IsBlocked)
        {
            return device;
        }

        var why = string.IsNullOrWhiteSpace(reason) ? "blocked in the portal" : reason.Trim()[..Math.Min(reason.Trim().Length, 200)];
        await revoke.HandleAsync(deviceId, why, cancellationToken);
        await audit.WriteAsync(actor.TenantId, actor.UserId, "device.blocked", $"{device.Name} ({deviceId}): {why}", cancellationToken);
        return device;
    }

    /// <summary>One-time code for a new device joining one of the owner's stores. The code is shown once and not stored readable.</summary>
    public async Task<CreatedActivationCode> CreateJoinCodeAsync(PortalActor actor, Guid storeId, int hours, string? note,
        CancellationToken cancellationToken = default)
    {
        var store = (await queries.StoresAsync(actor.TenantId, cancellationToken)).FirstOrDefault(s => s.Id == storeId)
                    ?? throw new PortalNotFoundException("That branch is not in your business.");
        var tenantCode = await queries.TenantCodeAsync(actor.TenantId, cancellationToken)
                         ?? throw new PortalNotFoundException("Business not found.");
        var created = await codes.HandleAsync(ActivationCodeKind.JoinBranch, tenantCode, store.Code, hours, note, cancellationToken);
        await audit.WriteAsync(actor.TenantId, actor.UserId, "activation_code.created", $"store {store.Code}, {hours} h", cancellationToken);
        return created;
    }

    /// <summary>
    /// One-time code with which a counter moves to another branch (docs/SPRINT-30.md). Nothing changes until it is typed on the device,
    /// because only the device knows whether everything on it was uploaded.
    /// </summary>
    public async Task<CreatedActivationCode> CreateMoveCodeAsync(PortalActor actor, Guid deviceId, Guid storeId, CancellationToken cancellationToken = default)
    {
        var device = (await queries.DevicesAsync(actor.TenantId, cancellationToken)).FirstOrDefault(d => d.Id == deviceId)
                     ?? throw new PortalNotFoundException("That counter is not in your business.");
        var store = (await queries.StoresAsync(actor.TenantId, cancellationToken)).FirstOrDefault(s => s.Id == storeId)
                    ?? throw new PortalNotFoundException("That branch is not in your business.");
        if (device.IsBlocked)
        {
            throw new PortalNotFoundException("That counter is blocked, so it can't move. Add it to the other branch as a new counter.");
        }

        if (device.StoreId == store.Id)
        {
            throw new PortalNotFoundException($"{device.Name} is already in {store.Name}.");
        }

        var tenantCode = await queries.TenantCodeAsync(actor.TenantId, cancellationToken)
                         ?? throw new PortalNotFoundException("Business not found.");
        var note = $"Moves {device.Name}";
        var created = await codes.HandleAsync(ActivationCodeKind.JoinBranch, tenantCode, store.Code, 24, note[..Math.Min(100, note.Length)],
            cancellationToken, forMove: true);
        await audit.WriteAsync(actor.TenantId, actor.UserId, "device.move_code_created", $"{device.Name} ({deviceId}): {device.StoreName} to {store.Name}",
            cancellationToken);
        return created;
    }

    public async Task<int> RetryParkedAsync(PortalActor actor, CancellationToken cancellationToken = default)
    {
        var count = await queries.RequeueParkedAsync(actor.TenantId, cancellationToken);
        await audit.WriteAsync(actor.TenantId, actor.UserId, "sync.parked_retried", $"{count} record(s)", cancellationToken);
        return count;
    }
}

public sealed class PortalNotFoundException(string message) : Exception(message);

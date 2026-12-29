using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Devices;

namespace UniversalPOS.Application.Devices;

/// <summary>Puts this device's database aside, complete and never pruned, so the device starts as new.</summary>
public interface IFreshStart
{
    /// <summary>Takes effect the next time the database is opened (<c>DatabaseInitializer</c>).</summary>
    Task RequestAsync(CancellationToken cancellationToken = default);
}

/// <param name="ActivationCode">The device code of the branch to go to, from the counter's page on the owner portal.</param>
public sealed record MoveToBranchCommand(string ActivationCode, string OwnerPassword);

/// <param name="Refused">Records the cloud refused. They stay in this device's old database and in the backup only.</param>
public sealed record MoveToBranchPlan(string DeviceName, string FromBranch, string ToBranch, int Refused);

/// <summary>
/// Device side of moving to another branch (docs/SPRINT-30.md). Sales, stock, readings and the receipt series belong to the branch
/// and stay there. The device becomes a new counter in the other branch with its own numbers, so nothing is ever mixed.
/// </summary>
public sealed class MoveToBranchHandler(
    DeviceCloudLinkHandler link,
    ICloudDeviceApi api,
    DeviceTokenProvider tokens,
    IDeviceCredentialVault vault,
    SyncPushService sync,
    IOutboxQueries outbox,
    IOutboxSender sender,
    ICashRepository cash,
    IHeldCartRepository held,
    IOpenOrderRepository orders,
    IEJournal journal,
    IBranchRepository branches,
    IDeviceRepository devices,
    IAppSettingsRepository settings,
    IFreshStart freshStart,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    IClock clock)
{
    /// <summary>Checks everything and says what would happen. Changes nothing except uploading what still waits.</summary>
    public async Task<MoveToBranchPlan> CheckAsync(MoveToBranchCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await link.EnsureOwnerAsync(command.OwnerPassword, cancellationToken);
        if (await link.GetStatusAsync(cancellationToken) is not { IsLinked: true, NeedsReconnect: false })
        {
            throw new ValidationException("This device is not connected to the cloud account. Reconnect it first.");
        }

        if (await cash.GetOpenAsync(actor.DeviceId, cancellationToken) is not null)
        {
            throw new ValidationException("Close the shift first (Cash drawer), then move the device.");
        }

        if ((await held.ListAsync(actor.DeviceId, cancellationToken)).Count > 0 || (await orders.ListOpenAsync(actor.DeviceId, cancellationToken)).Count > 0)
        {
            throw new ValidationException("There are held sales or open orders on this device. Finish or remove them first.");
        }

        var to = await api.MoveAsync(await TokenAsync(cancellationToken), new MoveDeviceRequest(command.ActivationCode, false), cancellationToken);

        // The receipts journal is only on this device, so a file with all of it must exist outside before the device starts as new.
        var backup = DateTimeOffset.TryParse(await settings.GetAsync(AppSettingKeys.BackupLastAt, cancellationToken), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var at) ? at.ToUniversalTime() : DateTimeOffset.UnixEpoch;
        if ((await journal.ListAsync(new EJournalQuery(actor.DeviceId, backup, clock.UtcNow.AddDays(1), null, null, 1), cancellationToken)).Count > 0)
        {
            throw new ValidationException("Save a backup file first (Settings, Backup). It must be newer than the last receipt on this device.");
        }

        await sync.PushAsync(retryNow: true, cancellationToken); // records that failed while offline would otherwise wait for their next try
        var run = await sync.SyncNowAsync(cancellationToken);
        var waiting = await outbox.CountPendingAsync(cancellationToken);
        if (waiting > 0)
        {
            throw new ValidationException($"{waiting:N0} record(s) are not uploaded yet, so the device can't move. {run.Error ?? "Try again in a moment."}");
        }

        var branch = await branches.GetAsync(actor.BranchId, cancellationToken) ?? throw new ValidationException("Branch not found.");
        var device = await devices.GetAsync(actor.DeviceId, cancellationToken) ?? throw new ValidationException("Device not found.");
        return new MoveToBranchPlan(device.DeviceName, branch.Name, to.BranchName, (await sender.SummaryAsync(cancellationToken)).Rejected);
    }

    /// <summary>
    /// Leaves the present branch. The app then opens the database again, which puts the old one aside, and joins with the same code
    /// (<see cref="DeviceCloudLinkHandler.JoinAccountAsync"/>). When the cloud can't be reached nothing has changed.
    /// </summary>
    public async Task LeaveAsync(MoveToBranchCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var plan = await CheckAsync(command, cancellationToken);
        var actor = await link.EnsureOwnerAsync(command.OwnerPassword, cancellationToken);
        var token = await TokenAsync(cancellationToken);
        var leave = new MoveDeviceRequest(command.ActivationCode, true);
        try
        {
            await api.MoveAsync(token, leave, cancellationToken);
        }
        catch (CloudRequestException ex) when (ex.InnerException is not null)
        {
            // The answer got lost, or the request never arrived. Ask again: a refused device means the first one did arrive.
            try
            {
                await api.MoveAsync(token, leave, cancellationToken);
            }
            catch (CloudRequestException again) when (again.StatusCode == 401)
            {
            }
        }

        // From here the cloud no longer knows this device in the old branch, so the local steps must not be cancelled.
        await unitOfWork.ExecuteAsync(ct => auditLog.AppendAsync(new AuditEntry("device.left_branch", "device", actor.DeviceId, actor.TenantId,
            actor.BranchId, actor.DeviceId, actor.UserId, NewValues: AuditJson.Of(new { plan.FromBranch, plan.ToBranch })), ct), CancellationToken.None);
        await vault.ClearAsync(CancellationToken.None);
        tokens.Forget();
        await freshStart.RequestAsync(CancellationToken.None);
    }

    private async Task<string> TokenAsync(CancellationToken ct) =>
        await tokens.GetAccessTokenAsync(false, ct) ?? throw new ValidationException("This device is not connected to the cloud account. Reconnect it first.");
}

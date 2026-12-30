using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Sync;
using UniversalPOS.Contracts.Devices;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Devices;

/// <summary>Puts this device's database aside, complete and never pruned, so the device starts as new.</summary>
public interface IFreshStart
{
    /// <summary>Takes effect the next time the database is opened (<c>DatabaseInitializer</c>).</summary>
    Task RequestAsync(CancellationToken cancellationToken = default);
}

/// <param name="ActivationCode">
/// The device code of the branch to go to, from the owner portal of the business it goes to. Null resets the device: it leaves and joins nothing.
/// </param>
public sealed record LeaveDeviceCommand(string? ActivationCode, string OwnerPassword);

/// <param name="ToBusiness">Null for a reset.</param>
/// <param name="SameBusiness">It goes to another branch of its own business.</param>
/// <param name="Refused">Records the cloud refused. They stay in this device's old database and in the backup only.</param>
/// <param name="NotUploaded">Records the cloud never got, because the device is not connected. They too stay behind.</param>
/// <param name="StillListed">The old account can't be told now, so it goes on listing this device until its owner blocks it there.</param>
public sealed record LeaveDevicePlan(string DeviceName, string FromBusiness, string FromBranch, string? ToBusiness, string? ToBranch,
    bool SameBusiness, int Refused, int NotUploaded, bool StillListed);

/// <summary>
/// Device side of transferring this device (to another branch or another account) and of resetting it (docs/SPRINT-30.md, SPRINT-45.md).
/// Sales, stock, readings and the receipt series belong to the old place and stay there. The device starts with an empty database and,
/// in its new place, is a new counter with its own numbers, so nothing of two businesses is ever mixed.
/// </summary>
public sealed class LeaveDeviceHandler(
    DeviceCloudLinkHandler link,
    ICloudDeviceApi api,
    DeviceTokenProvider tokens,
    IDeviceCredentialVault vault,
    DeviceAccessState accessState,
    SyncPushService sync,
    IOutboxQueries outbox,
    IOutboxSender sender,
    ICashRepository cash,
    IHeldCartRepository held,
    IOpenOrderRepository orders,
    IEJournal journal,
    ITerminalRegistrationRepository registrations,
    ITenantRepository tenants,
    IBranchRepository branches,
    IDeviceRepository devices,
    IAppSettingsRepository settings,
    IFreshStart freshStart,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    IClock clock)
{
    /// <summary>A backup file must be this fresh when records that the cloud never got stay behind.</summary>
    private static readonly TimeSpan FreshBackup = TimeSpan.FromHours(24);

    /// <summary>Checks everything and says what would happen. Changes nothing except uploading what still waits.</summary>
    public async Task<LeaveDevicePlan> CheckAsync(LeaveDeviceCommand command, CancellationToken cancellationToken = default) =>
        (await PrepareAsync(command, cancellationToken)).Plan;

    /// <summary>
    /// Leaves the present place. The app then opens the database again, which puts the old one aside, and after a transfer joins with the
    /// same code (<see cref="DeviceCloudLinkHandler.JoinAccountAsync"/>). When the cloud can't be reached nothing has changed.
    /// </summary>
    public async Task LeaveAsync(LeaveDeviceCommand command, CancellationToken cancellationToken = default)
    {
        var (plan, actor, connected) = await PrepareAsync(command, cancellationToken);
        if (connected)
        {
            var token = await TokenAsync(cancellationToken);
            Task Leave() => plan.SameBusiness
                ? api.MoveAsync(token, new MoveDeviceRequest(command.ActivationCode!, true), cancellationToken)
                : api.LeaveAsync(token, new LeaveDeviceRequest(command.ActivationCode is null), cancellationToken);
            try
            {
                await Leave();
            }
            catch (CloudRequestException ex) when (ex.InnerException is not null)
            {
                // The answer got lost, or the request never arrived. Ask again: a refused device means the first one did arrive.
                try
                {
                    await Leave();
                }
                catch (CloudRequestException again) when (again.StatusCode == 401)
                {
                }
            }
        }

        // From here the cloud no longer knows this device in its old place, so the local steps must not be cancelled.
        await unitOfWork.ExecuteAsync(ct => auditLog.AppendAsync(new AuditEntry(plan switch
        {
            { ToBusiness: null } => "device.reset",
            { SameBusiness: true } => "device.left_branch",
            _ => "device.left_account",
        }, "device", actor.DeviceId, actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId,
            NewValues: AuditJson.Of(new { plan.FromBranch, plan.ToBusiness, plan.ToBranch, plan.NotUploaded, plan.Refused })), ct), CancellationToken.None);
        await vault.ClearAsync(CancellationToken.None);
        tokens.Forget();
        await freshStart.RequestAsync(CancellationToken.None);
    }

    private async Task<(LeaveDevicePlan Plan, Actor Actor, bool Connected)> PrepareAsync(LeaveDeviceCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await link.EnsureOwnerAsync(command.OwnerPassword, cancellationToken, allowMoved: true);
        if (!actor.IsOwner)
        {
            // A role can be given the right to link the business; this stays with the owner (owner's rule, Dec 30, 2026).
            throw new ForbiddenException(Permissions.BusinessLink, "Only an owner can transfer or reset this device.");
        }

        var dataMoved = await accessState.GetMovedAtAsync(cancellationToken) is not null; // its data lives on in another device already
        var status = await link.GetStatusAsync(cancellationToken);
        var connected = status is { IsLinked: true, NeedsReconnect: false } && !dataMoved;

        if (!dataMoved)
        {
            await EnsureNothingOpenAsync(actor, cancellationToken);
        }

        var to = command.ActivationCode is { } code ? await DestinationAsync(code, actor, cancellationToken) : null;
        var sameBusiness = to?.TenantId == actor.TenantId;
        if (!sameBusiness && !dataMoved && await registrations.GetCurrentAsync(actor.DeviceId, clock.UtcNow, cancellationToken) is { IsComplete: true })
        {
            // The totals and numbers of a registered terminal may never start again (COMPLIANCE-PH.md).
            throw new ValidationException("This device is registered with the BIR, so its numbers and totals can't start again. "
                + "When the BIR has cancelled that registration, clear it under BIR registration first.");
        }

        var notUploaded = connected || dataMoved ? 0 : await outbox.CountPendingAsync(cancellationToken);
        if (!dataMoved)
        {
            await EnsureBackupAsync(actor, notUploaded > 0, cancellationToken);
        }

        if (connected)
        {
            await UploadAllAsync(cancellationToken);
        }

        var tenant = await tenants.GetAsync(actor.TenantId, cancellationToken) ?? throw new ValidationException("Business not found.");
        var branch = await branches.GetAsync(actor.BranchId, cancellationToken) ?? throw new ValidationException("Branch not found.");
        var device = await devices.GetAsync(actor.DeviceId, cancellationToken) ?? throw new ValidationException("Device not found.");
        return (new LeaveDevicePlan(device.DeviceName, tenant.Name, branch.Name, to?.BusinessName, to?.BranchName, sameBusiness,
            (await sender.SummaryAsync(cancellationToken)).Rejected, notUploaded,
            StillListed: !connected && !dataMoved && tenant.IsLinkedToCloud && status.RevokedAt is null), actor, connected);
    }

    private async Task EnsureNothingOpenAsync(Actor actor, CancellationToken ct)
    {
        if (await cash.GetOpenAsync(actor.DeviceId, ct) is not null)
        {
            throw new ValidationException("Close the shift first (Cash drawer), then try again.");
        }

        if ((await held.ListAsync(actor.DeviceId, ct)).Count > 0 || (await orders.ListOpenAsync(actor.DeviceId, ct)).Count > 0)
        {
            throw new ValidationException("There are held sales or open orders on this device. Finish or remove them first.");
        }
    }

    private async Task<CheckDeviceCodeResponse> DestinationAsync(string code, Actor actor, CancellationToken ct)
    {
        if (DeviceSigning.NormalizeCode(code).Length != 12)
        {
            throw new ValidationException("Enter the 12-character counter code, e.g. ABCD-EFGH-JKMN.");
        }

        var to = await api.CheckCodeAsync(new CheckDeviceCodeRequest(code), ct);
        if (to.BranchId == actor.BranchId)
        {
            throw new ValidationException($"This device is already in {to.BranchName}. Make a code for the other branch or account.");
        }

        // A counter that goes to another branch of its own business gives up its place first, so a full plan is no reason to refuse.
        return to.TenantId != actor.TenantId && to.NoRoom is { } why ? throw new ValidationException($"{to.BusinessName}: {why}") : to;
    }

    private async Task EnsureBackupAsync(Actor actor, bool recordsStayBehind, CancellationToken ct)
    {
        // The receipts journal is only on this device, so a file with all of it must exist outside before the device starts as new.
        var backup = DateTimeOffset.TryParse(await settings.GetAsync(AppSettingKeys.BackupLastAt, ct), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var at) ? at.ToUniversalTime() : DateTimeOffset.UnixEpoch;
        if ((await journal.ListAsync(new EJournalQuery(actor.DeviceId, backup, clock.UtcNow.AddDays(1), null, null, 1), ct)).Count > 0)
        {
            throw new ValidationException("Save a backup file first (Settings, Backup). It must be newer than the last receipt on this device.");
        }

        if (recordsStayBehind && clock.UtcNow - backup > FreshBackup)
        {
            throw new ValidationException("Save a backup file first (Settings, Backup). This device has records that are not in the cloud, so the file must be from today.");
        }
    }

    private async Task UploadAllAsync(CancellationToken ct)
    {
        await sync.PushAsync(retryNow: true, ct); // records that failed while offline would otherwise wait for their next try
        var run = await sync.SyncNowAsync(ct);
        var waiting = await outbox.CountPendingAsync(ct);
        if (waiting > 0)
        {
            throw new ValidationException($"{waiting:N0} record(s) are not uploaded yet, so the device can't leave. {run.Error ?? "Try again in a moment."}");
        }
    }

    private async Task<string> TokenAsync(CancellationToken ct) =>
        await tokens.GetAccessTokenAsync(false, ct) ?? throw new ValidationException("This device is not connected to the cloud account. Reconnect it first.");
}

using System.Globalization;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Devices;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Abstractions.Sync;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Devices;

namespace UniversalPOS.Application.Backup;

/// <param name="NewDeviceId">Set for <see cref="RestoreMode.CopyMasterData"/>: this device's new terminal id.</param>
/// <param name="SkippedSalesNumbers">Invoice numbers the old device issued after the backup; this device continues after them.</param>
public sealed record RestoreOutcome(
    RestoreMode Mode,
    BackupManifest Manifest,
    Guid? NewDeviceId,
    (long First, long Last)? SkippedSalesNumbers,
    (long First, long Last)? SkippedZNumbers);

/// <summary>
/// Finishes a restore after the database start-up applied the file: "Copy master data" becomes a new terminal without the
/// source's records; "Restore everything" continues the series after any numbers the old device printed after the backup.
/// Cloud sign-in of the old device is never carried over. Safe to run again after a crash.
/// </summary>
public sealed class PostRestoreHandler(
    IRestoreState restoreState,
    DeviceContextReader deviceContext,
    IBranchRepository branches,
    IDeviceRepository devices,
    IDocumentSeriesRepository series,
    IAppSettingsRepository settings,
    IDeviceCredentialVault credentials,
    IOutboxWriter outbox,
    IEJournal journal,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    IIdGenerator ids,
    IClock clock)
{
    /// <returns>Null when there was no restore to finish.</returns>
    public async Task<RestoreOutcome?> RunAsync(string deviceName, DevicePlatform platform, string appVersion, CancellationToken cancellationToken = default)
    {
        var restore = await restoreState.GetAppliedAsync(cancellationToken);
        if (restore is null)
        {
            return null;
        }

        var m = restore.Manifest;
        if (restore.Mode == RestoreMode.CopyMasterData)
        {
            await restoreState.ClearTerminalRecordsAsync(cancellationToken);
        }

        await credentials.ClearAsync(cancellationToken);
        Guid? newDeviceId = null;
        (long, long)? skippedInvoices = null;
        (long, long)? skippedZ = null;
        var now = clock.UtcNow;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            var ctx = await deviceContext.GetRequiredAsync(ct);
            foreach (var key in new[] { AppSettingKeys.CloudLinkedAt, AppSettingKeys.CloudRevokedAt, AppSettingKeys.CloudRevokedReason,
                         AppSettingKeys.CloudLastTokenRefreshAt,
                         AppSettingKeys.DeviceMovedAt,
                         AppSettingKeys.KioskSetup }) // a restored store opens as a store, also from the backup of a kiosk
            {
                await settings.SetAsync(key, string.Empty, ct);
            }

            if (restore.Mode == RestoreMode.CopyMasterData)
            {
                await settings.SetAsync(AppSettingKeys.SelfOrderTill, string.Empty, ct); // kiosks stay with the first till
            }

            var deviceId = ctx.DeviceId;
            if (restore.Mode == RestoreMode.CopyMasterData && ctx.DeviceId == m.DeviceId)
            {
                var branch = await branches.GetAsync(ctx.BranchId, ct) ?? throw new ValidationException("The file's branch is missing.");
                var device = new Device(ids.NewId(), branch, deviceName, platform, appVersion, now);
                devices.Add(device);
                await settings.SetAsync(AppSettingKeys.CurrentDeviceId, device.Id.ToString(), ct);
                await outbox.EnqueueAsync(SyncEventTypes.DeviceRegistered, "device", device.Id, new
                {
                    device.Id,
                    device.TenantId,
                    device.BranchId,
                    device.DeviceName,
                    Platform = device.Platform.ToString(),
                    device.AppVersion,
                    device.CreatedAt,
                }, ct);
                deviceId = device.Id;
                newDeviceId = device.Id;
            }
            else if (restore.Mode == RestoreMode.Everything)
            {
                skippedInvoices = await SkipAsync(ctx, SeriesType.Invoice, restore.LastSalesNumber, "invoice", ct);
                skippedZ = await SkipAsync(ctx, SeriesType.ZReading, restore.LastZNumber, "Z-reading", ct);
                if (await devices.GetAsync(ctx.DeviceId, ct) is { } device)
                {
                    device.RecordSeen(appVersion, now);
                }
            }

            await auditLog.AppendAsync(new AuditEntry("backup.restored", "device", deviceId, ctx.TenantId, ctx.BranchId, deviceId,
                restore.StagedBy, NewValues: AuditJson.Of(new
                {
                    mode = restore.Mode.ToString(),
                    kind = m.Kind.ToString(),
                    fileCreatedAt = m.CreatedAt,
                    fromDevice = m.DeviceId,
                    fromDeviceName = m.DeviceName,
                    m.Series,
                    skippedInvoices = skippedInvoices is { } s ? new { first = s.Item1, last = s.Item2 } : null,
                    skippedZ = skippedZ is { } z ? new { first = z.Item1, last = z.Item2 } : null,
                })), ct);
        }, cancellationToken);

        await restoreState.MarkFinishedAsync(cancellationToken);
        return new RestoreOutcome(restore.Mode, m, newDeviceId, skippedInvoices, skippedZ);
    }

    private async Task<(long, long)?> SkipAsync(DeviceContext ctx, SeriesType type, long? lastIssued, string what, CancellationToken ct)
    {
        if (lastIssued is not { } last || last <= 0)
        {
            return null;
        }

        var row = await series.GetAsync(ctx.DeviceId, type, ct);
        if (row is null)
        {
            row = new DocumentSeries(ids.NewId(), ctx.TenantId, ctx.DeviceId, type);
            series.Add(row);
        }

        if (row.SkipTo(last) is not { } range)
        {
            return null;
        }

        var text = string.Join('\n',
            "NUMBERS SKIPPED AFTER RESTORE",
            string.Create(CultureInfo.InvariantCulture, $"{what.ToUpperInvariant()} {DocumentSeries.Format(range.First)} TO {DocumentSeries.Format(range.Last)}"),
            "WERE ISSUED ON THE OLD DEVICE AFTER",
            "THE LAST BACKUP AND COULD NOT BE",
            "RECOVERED. THIS TERMINAL CONTINUES",
            string.Create(CultureInfo.InvariantCulture, $"FROM {DocumentSeries.Format(range.Last + 1)}."));
        await journal.AppendAsync(new EJournalInput(ctx.TenantId, ctx.BranchId, ctx.DeviceId, null, "GAP", ids.NewId(),
            $"{DocumentSeries.Format(range.First)}-{DocumentSeries.Format(range.Last)}", text), ct);
        return range;
    }
}

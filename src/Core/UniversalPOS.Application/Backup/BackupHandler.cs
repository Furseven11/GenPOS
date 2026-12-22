using System.Globalization;
using System.Text;
using UniversalPOS.Application.Abstractions;
using UniversalPOS.Application.Abstractions.Persistence;
using UniversalPOS.Application.Catalog;
using UniversalPOS.Application.Common;
using UniversalPOS.Application.Identity;
using UniversalPOS.Application.Organization;
using UniversalPOS.Application.Sales;
using UniversalPOS.Domain.Compliance;
using UniversalPOS.Domain.Identity;

namespace UniversalPOS.Application.Backup;

public sealed record BackupStatus(
    DateTimeOffset? LastBackupAt,
    DateTimeOffset? LastAutomaticAt,
    bool AutomaticEnabled,
    bool HasAutomaticPassphrase,
    DateTimeOffset? MovedAt);

/// <summary>What this device can do with an opened backup file, and why not.</summary>
/// <param name="EverythingBlockedReason">Null when "Restore everything" is allowed.</param>
/// <param name="CopyBlockedReason">Null when "Copy products, customers and users" is allowed.</param>
/// <param name="ImportBlockedReason">Null when "Import products into this business" is allowed.</param>
/// <param name="AsksForLastNumbers">
/// "Restore everything" on another device from a backup that is not a move file: the old device may have issued numbers
/// after the backup, so the restore asks for the last numbers it printed and must be confirmed.
/// </param>
public sealed record RestoreOptions(
    BackupManifest Manifest,
    bool ThisDeviceIsSetUp,
    string? EverythingBlockedReason,
    string? CopyBlockedReason,
    string? ImportBlockedReason,
    bool AsksForLastNumbers);

/// <param name="ConfirmOldDeviceRetired">Required when <see cref="RestoreOptions.AsksForLastNumbers"/>.</param>
public sealed record StageRestoreCommand(
    RestoreMode Mode,
    long? LastSalesNumber = null,
    long? LastZNumber = null,
    bool ConfirmOldDeviceRetired = false);

public sealed record ImportProductsResult(
    int Added,
    int AlreadyThere,
    IReadOnlyList<string> AlreadyThereNames,
    int Photos,
    int NewUnits,
    CatalogImportSummary? Catalog,
    IReadOnlyList<CatalogImportIssue> Errors);

/// <summary>
/// One-file backup, restore and transfer between devices without internet (docs/SPRINT-09.md). The file is encrypted
/// with a passphrase; what may be restored where is decided here so two devices can never share an invoice series.
/// </summary>
public sealed class BackupHandler(
    IAuthorizationService authorization,
    DeviceContextReader deviceContext,
    GetCurrentBusinessHandler business,
    IDeviceRepository devices,
    IDocumentSeriesRepository series,
    ITerminalRegistrationRepository registrations,
    ICashRepository cash,
    IAppSettingsRepository settings,
    IBackupArchive archive,
    IBackupSecretStore secrets,
    IRestoreState restoreState,
    IProductRepository products,
    IUnitRepository units,
    CatalogCsvHandler catalogCsv,
    CatalogSetupHandler catalogSetup,
    ProductSalesSetupHandler productSetup,
    Licensing.LicenceGate licences,
    IUnitOfWork unitOfWork,
    IAuditLog auditLog,
    IClock clock)
{
    public const int MinPassphraseLength = 8;
    public const int MaxAlreadyThereNames = 50;

    public async Task<BackupStatus> GetStatusAsync(CancellationToken cancellationToken = default) => new(
        await ReadTimeAsync(AppSettingKeys.BackupLastAt, cancellationToken),
        await ReadTimeAsync(AppSettingKeys.BackupLastAutomaticAt, cancellationToken),
        await settings.GetAsync(AppSettingKeys.BackupAutomaticEnabled, cancellationToken) == "true",
        !string.IsNullOrEmpty(await secrets.GetPassphraseAsync(cancellationToken)),
        await ReadTimeAsync(AppSettingKeys.DeviceMovedAt, cancellationToken));

    /// <summary>
    /// Saves a backup file. With <paramref name="moveOut"/> the file is a move file: the shift must be closed, and this
    /// device becomes read-only as soon as the file is written, so only the device that restores it can sell on.
    /// </summary>
    public async Task<BackupManifest> ExportAsync(Stream output, string passphrase, bool moveOut, Guid? approvalId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        CheckPassphrase(passphrase);
        var actor = await authorization.EnsureAsync(moveOut ? Permissions.BackupRestore : Permissions.BackupExport, approvalId,
            cancellationToken);
        if (moveOut)
        {
            if (await ReadTimeAsync(AppSettingKeys.DeviceMovedAt, cancellationToken) is not null)
            {
                throw new ValidationException("This device's data was already moved. Restore the move file on the new device.");
            }

            if (await cash.GetOpenAsync(actor.DeviceId, cancellationToken) is not null)
            {
                throw new ValidationException("Close the shift first (Cash drawer), then make the move file.");
            }
        }

        var source = await SourceAsync(moveOut ? BackupKind.Move : BackupKind.Full, cancellationToken);
        var manifest = await archive.WriteAsync(output, passphrase, source, cancellationToken);
        var now = clock.UtcNow;
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await settings.SetAsync(AppSettingKeys.BackupLastAt, Iso(now), ct);
            if (moveOut)
            {
                await settings.SetAsync(AppSettingKeys.DeviceMovedAt, Iso(now), ct);
            }

            await auditLog.AppendAsync(new AuditEntry(moveOut ? "backup.moved_out" : "backup.exported", "device", actor.DeviceId,
                actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId,
                NewValues: AuditJson.Of(new { kind = manifest.Kind.ToString(), manifest.Products, manifest.Sales, manifest.Series, approvedBy = actor.ApprovedBy })),
                ct);
        }, cancellationToken);
        return manifest;
    }

    /// <summary>The daily automatic backup (no user needed). Returns null when automatic backups are off or have no passphrase.</summary>
    public async Task<BackupManifest?> WriteAutomaticAsync(Stream output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        var passphrase = await secrets.GetPassphraseAsync(cancellationToken);
        if (string.IsNullOrEmpty(passphrase)
            || await settings.GetAsync(AppSettingKeys.BackupAutomaticEnabled, cancellationToken) != "true"
            || await deviceContext.GetAsync(cancellationToken) is null
            || await ReadTimeAsync(AppSettingKeys.DeviceMovedAt, cancellationToken) is not null)
        {
            return null;
        }

        var manifest = await archive.WriteAsync(output, passphrase, await SourceAsync(BackupKind.Automatic, cancellationToken), cancellationToken);
        var now = Iso(clock.UtcNow);
        await unitOfWork.ExecuteAsync(async ct =>
        {
            await settings.SetAsync(AppSettingKeys.BackupLastAt, now, ct);
            await settings.SetAsync(AppSettingKeys.BackupLastAutomaticAt, now, ct);
        }, cancellationToken);
        return manifest;
    }

    /// <summary>True when automatic backups are on and the last one is older than <paramref name="interval"/>.</summary>
    public async Task<bool> IsAutomaticDueAsync(TimeSpan interval, CancellationToken cancellationToken = default)
    {
        var status = await GetStatusAsync(cancellationToken);
        return status.AutomaticEnabled && status.HasAutomaticPassphrase
               && (status.LastAutomaticAt is not { } last || clock.UtcNow - last >= interval);
    }

    /// <summary>Turns daily automatic backups on (with the passphrase to use) or off.</summary>
    public async Task SetAutomaticAsync(bool enabled, string? passphrase, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        var actor = await authorization.EnsureAsync(Permissions.BackupExport, approvalId, cancellationToken);
        if (enabled)
        {
            if (string.IsNullOrEmpty(passphrase))
            {
                if (string.IsNullOrEmpty(await secrets.GetPassphraseAsync(cancellationToken)))
                {
                    throw new ValidationException("Enter a passphrase for the automatic backups.");
                }
            }
            else
            {
                CheckPassphrase(passphrase);
                await secrets.SetPassphraseAsync(passphrase, cancellationToken);
            }
        }

        await unitOfWork.ExecuteAsync(async ct =>
        {
            await settings.SetAsync(AppSettingKeys.BackupAutomaticEnabled, enabled ? "true" : "false", ct);
            await auditLog.AppendAsync(new AuditEntry("backup.automatic_set", "device", actor.DeviceId, actor.TenantId, actor.BranchId,
                actor.DeviceId, actor.UserId, NewValues: AuditJson.Of(new { enabled, passphraseChanged = !string.IsNullOrEmpty(passphrase) })), ct);
        }, cancellationToken);
    }

    /// <summary>What this device may do with the opened file. Writes nothing.</summary>
    public async Task<RestoreOptions> InspectAsync(IOpenedBackup opened, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(opened);
        var m = opened.Manifest;
        var ctx = await deviceContext.GetAsync(cancellationToken);
        if (opened.MadeByNewerApp)
        {
            const string newer = "This file was made by a newer version of the app. Update this app first, then restore.";
            return new RestoreOptions(m, ctx is not null, newer, newer, newer, false);
        }

        if (ctx is null)
        {
            return new RestoreOptions(m, false, null,
                m.Kind == BackupKind.Move ? "A move file restores everything (it continues the old device's numbers)." : null,
                "Set up this device first (or restore everything), then import products.",
                m.Kind != BackupKind.Move);
        }

        const string notEmpty = "This device already has a business. Copying works only on a new (not yet set up) device; "
                                + "use Import products to add the file's products here.";
        if (ctx.TenantId != m.TenantId)
        {
            return new RestoreOptions(m, true,
                "This device holds another business. Its sales and numbers can't be mixed with the file's. Use Import products, "
                + "or restore everything on a new device.",
                notEmpty, null, false);
        }

        string? everything;
        if (ctx.DeviceId == m.DeviceId)
        {
            var now = await NumbersAsync(ctx.DeviceId, cancellationToken);
            everything = now.SalesNumber > m.Series.SalesNumber || now.VoidNumber > m.Series.VoidNumber || now.ReturnNumber > m.Series.ReturnNumber
                         || now.ZNumber > m.Series.ZNumber
                ? $"This device has issued numbers after this backup (last invoice {DocumentSeries.Format(now.SalesNumber)}, file "
                  + $"{DocumentSeries.Format(m.Series.SalesNumber)}). Restoring it would issue those numbers again, so it is not allowed."
                : null;
        }
        else
        {
            var now = await NumbersAsync(ctx.DeviceId, cancellationToken);
            everything = now.SalesNumber + now.VoidNumber + now.ReturnNumber + now.ZNumber > 0
                ? "This device has already issued its own numbers, so it can't take over another device's series."
                : null;
        }

        return new RestoreOptions(m, true, everything, notEmpty, null, everything is null && m.Kind != BackupKind.Move && ctx.DeviceId != m.DeviceId);
    }

    /// <summary>
    /// Checks the choice and prepares the restore. The app then re-opens the database, which applies it (a safety copy
    /// of the current database is kept), and <see cref="PostRestoreHandler"/> finishes it.
    /// </summary>
    public async Task StageRestoreAsync(IOpenedBackup opened, StageRestoreCommand command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(opened);
        ArgumentNullException.ThrowIfNull(command);
        var options = await InspectAsync(opened, cancellationToken);
        Guid? userId = null;
        if (options.ThisDeviceIsSetUp)
        {
            userId = (await authorization.EnsureAsync(Permissions.BackupRestore, null, cancellationToken)).UserId;
        }

        var blocked = command.Mode == RestoreMode.Everything ? options.EverythingBlockedReason : options.CopyBlockedReason;
        if (blocked is not null)
        {
            throw new ValidationException(blocked);
        }

        long? lastInvoice = null;
        long? lastZ = null;
        if (command.Mode == RestoreMode.Everything && options.AsksForLastNumbers)
        {
            if (!command.ConfirmOldDeviceRetired)
            {
                throw new ValidationException("Confirm that the old device is broken, lost or will not be used to sell again.");
            }

            var s = options.Manifest.Series;
            lastInvoice = CheckLast(command.LastSalesNumber, s.SalesNumber, "invoice");
            lastZ = CheckLast(command.LastZNumber, s.ZNumber, "Z-reading");
        }

        await opened.StageRestoreAsync(new PendingRestore(command.Mode, options.Manifest, lastInvoice, lastZ, clock.UtcNow, userId),
            cancellationToken);
    }

    /// <summary>
    /// "Import products from file" into this business (any business, also another account): new products are added with their
    /// photos; products already here (same barcode, SKU or name) are left exactly as they are. Sales, stock, balances and users
    /// never come across.
    /// </summary>
    public async Task<ImportProductsResult> ImportProductsAsync(IOpenedBackup opened, Guid? approvalId = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(opened);
        var actor = await authorization.EnsureAsync(Permissions.CatalogManage, approvalId, cancellationToken);
        await licences.EnsureFeatureAsync(Domain.Licensing.PlanFeatures.Import, cancellationToken);
        if (opened.MadeByNewerApp)
        {
            throw new ValidationException("This file was made by a newer version of the app. Update this app first.");
        }

        var catalog = await opened.ReadCatalogAsync(cancellationToken);
        var records = Csv.Parse(catalog.Csv);
        if (records.Count < 2)
        {
            return new ImportProductsResult(0, 0, [], 0, 0, null, []);
        }

        var header = records[0].Fields.Select(f => f.Trim().TrimStart('\uFEFF').ToLowerInvariant()).ToList();
        int Col(string name) => header.IndexOf(name);
        var (skuCol, nameCol, unitCol, barcodeCol) = (Col("sku"), Col("name"), Col("unit"), Col("barcodes"));
        string Field(IReadOnlyList<string> f, int i) => i >= 0 && i < f.Count ? f[i].Trim() : string.Empty;

        var existing = await products.ListAllAsync(actor.TenantId, cancellationToken);
        var skus = existing.Select(p => p.Sku).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = existing.Select(p => NameKey(p.Name)).ToHashSet(StringComparer.Ordinal);
        var barcodes = existing.SelectMany(p => p.Barcodes).Select(b => b.Code).ToHashSet(StringComparer.Ordinal);

        var keep = new StringBuilder();
        Csv.AppendRecord(keep, records[0].Fields);
        var alreadyThere = new List<string>();
        var added = new List<string>();
        var unitCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in records.Skip(1).GroupBy(r => Field(r.Fields, skuCol).ToUpperInvariant()))
        {
            var rows = group.ToList();
            var name = Csv.UnprotectText(Field(rows[0].Fields, nameCol));
            var codes = rows.SelectMany(r => Field(r.Fields, barcodeCol).Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (group.Key.Length == 0 || skus.Contains(group.Key) || names.Contains(NameKey(name)) || codes.Any(barcodes.Contains))
            {
                alreadyThere.Add(name.Length > 0 ? name : group.Key);
                continue;
            }

            added.Add(group.Key);
            foreach (var r in rows)
            {
                Csv.AppendRecord(keep, r.Fields);
                unitCodes.Add(Field(r.Fields, unitCol));
            }
        }

        if (added.Count == 0)
        {
            return new ImportProductsResult(0, alreadyThere.Count, alreadyThere.Take(MaxAlreadyThereNames).ToList(), 0, 0, null, []);
        }

        // Units the file uses that this business doesn't have yet (e.g. a custom SACK-50).
        var localUnits = (await units.ListAsync(actor.TenantId, cancellationToken)).Select(u => u.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var newUnits = 0;
        foreach (var unit in catalog.Units.Where(u => unitCodes.Contains(u.Code) && !localUnits.Contains(u.Code)))
        {
            await catalogSetup.SaveUnitAsync(new SaveUnitCommand(null, unit.Code, unit.Name, unit.DecimalPlaces, approvalId), cancellationToken);
            newUnits++;
        }

        var summary = await catalogCsv.ImportAsync(keep.ToString(), approvalId, cancellationToken);
        if (!summary.CanImport)
        {
            return new ImportProductsResult(0, alreadyThere.Count, alreadyThere.Take(MaxAlreadyThereNames).ToList(), 0, newUnits, summary, summary.Errors);
        }

        var photos = 0;
        foreach (var sku in added)
        {
            if (!catalog.PhotosBySku.TryGetValue(sku, out var bytes)
                || await products.GetBySkuAsync(actor.TenantId, sku, cancellationToken) is not { } product)
            {
                continue;
            }

            var file = await restoreState.SavePhotoAsync(bytes, cancellationToken);
            await productSetup.SetImageAsync(new SetProductImageCommand(product.Id, file, approvalId), cancellationToken);
            photos++;
        }

        await unitOfWork.ExecuteAsync(ct => auditLog.AppendAsync(new AuditEntry("backup.products_imported", "tenant", actor.TenantId,
            actor.TenantId, actor.BranchId, actor.DeviceId, actor.UserId,
            NewValues: AuditJson.Of(new
            {
                added = added.Count,
                alreadyThere = alreadyThere.Count,
                photos,
                newUnits,
                fromBusiness = opened.Manifest.BusinessName,
                fromTenant = opened.Manifest.TenantId,
            })), ct), cancellationToken);
        return new ImportProductsResult(added.Count, alreadyThere.Count, alreadyThere.Take(MaxAlreadyThereNames).ToList(), photos, newUnits,
            summary, []);
    }

    public static void CheckPassphrase(string? passphrase)
    {
        if (string.IsNullOrEmpty(passphrase) || passphrase.Length < MinPassphraseLength)
        {
            throw new ValidationException($"The passphrase needs at least {MinPassphraseLength} characters. Write it down: without it the file can't be opened.");
        }
    }

    private static long? CheckLast(long? entered, long inFile, string what)
    {
        if (entered is null || entered.Value == inFile)
        {
            return null;
        }

        if (entered.Value < inFile)
        {
            throw new ValidationException($"The last {what} number can't be lower than the one in the file ({DocumentSeries.Format(inFile)}).");
        }

        return entered.Value;
    }

    private async Task<BackupSource> SourceAsync(BackupKind kind, CancellationToken ct)
    {
        var ctx = await deviceContext.GetRequiredAsync(ct);
        var summary = await business.HandleAsync(ct) ?? throw new ValidationException("This device has not been set up yet.");
        var device = await devices.GetAsync(ctx.DeviceId, ct);
        var now = clock.UtcNow;
        var registration = await registrations.GetCurrentAsync(ctx.DeviceId, now, ct);
        return new BackupSource(kind, now, device?.AppVersion ?? string.Empty, ctx.TenantId, summary.BusinessName, ctx.BranchId,
            summary.BranchName, ctx.DeviceId, device?.DeviceName ?? string.Empty, registration is { IsComplete: true },
            await NumbersAsync(ctx.DeviceId, ct));
    }

    private async Task<BackupSeriesInfo> NumbersAsync(Guid deviceId, CancellationToken ct) => new(
        (await series.GetAsync(deviceId, SeriesType.Invoice, ct))?.LastNumber ?? 0,
        (await series.GetAsync(deviceId, SeriesType.Void, ct))?.LastNumber ?? 0,
        (await series.GetAsync(deviceId, SeriesType.Return, ct))?.LastNumber ?? 0,
        (await series.GetAsync(deviceId, SeriesType.ZReading, ct))?.LastNumber ?? 0);

    private static string NameKey(string name) => string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    private static string Iso(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private async Task<DateTimeOffset?> ReadTimeAsync(string key, CancellationToken ct) =>
        DateTimeOffset.TryParse(await settings.GetAsync(key, ct), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at.ToUniversalTime()
            : null;
}

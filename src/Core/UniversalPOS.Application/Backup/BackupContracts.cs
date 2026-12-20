namespace UniversalPOS.Application.Backup;

/// <summary>What a backup file is for (docs/SPRINT-09.md).</summary>
public enum BackupKind
{
    /// <summary>A copy of everything, made by hand. The device keeps working.</summary>
    Full = 1,

    /// <summary>Everything, to continue on another device. The device that made it became read-only at that moment.</summary>
    Move = 2,

    /// <summary>The daily automatic copy. Same content as <see cref="Full"/>.</summary>
    Automatic = 3,
}

/// <summary>How a backup file is restored on this device.</summary>
public enum RestoreMode
{
    /// <summary>
    /// Everything, as the same terminal: same invoice series, grand total, Z-counter, sales and stock. For a broken,
    /// lost or replaced device, or for a move file.
    /// </summary>
    Everything = 1,

    /// <summary>
    /// Products, prices, photos, customers, suppliers, users and settings of the same business, as a new terminal with
    /// its own series and no sales, stock quantities or balances from the file. For a second till.
    /// </summary>
    CopyMasterData = 2,
}

/// <summary>Last numbers of the backed-up terminal's series at the moment of the backup.</summary>
public sealed record BackupSeriesInfo(long SalesNumber, long VoidNumber, long ReturnNumber, long ZNumber);

/// <summary>Who and what made the file. Filled by the application; the archive adds counts and the schema version.</summary>
public sealed record BackupSource(
    BackupKind Kind,
    DateTimeOffset CreatedAt,
    string AppVersion,
    Guid TenantId,
    string BusinessName,
    Guid BranchId,
    string BranchName,
    Guid DeviceId,
    string DeviceName,
    bool BirRegistered,
    BackupSeriesInfo Series);

/// <summary>The description stored inside the encrypted file (readable only with the passphrase).</summary>
public sealed record BackupManifest(
    int FormatVersion,
    BackupKind Kind,
    DateTimeOffset CreatedAt,
    string AppVersion,
    string LastMigration,
    Guid TenantId,
    string BusinessName,
    Guid BranchId,
    string BranchName,
    Guid DeviceId,
    string DeviceName,
    bool BirRegistered,
    BackupSeriesInfo Series,
    int Products,
    int Customers,
    int Sales,
    int Photos,
    long DatabaseBytes);

/// <summary>A restore waiting to be applied at the next start of the database, or applied and waiting for its last step.</summary>
/// <param name="LastSalesNumber">Highest invoice number the old device printed, when it is higher than the file's.</param>
/// <param name="LastZNumber">Highest Z-reading number the old device printed, when it is higher than the file's.</param>
public sealed record PendingRestore(
    RestoreMode Mode,
    BackupManifest Manifest,
    long? LastSalesNumber,
    long? LastZNumber,
    DateTimeOffset StagedAt,
    Guid? StagedBy);

/// <summary>Products of a backup file as catalog CSV rows (docs/CATALOG-CSV.md), with their photos and custom units.</summary>
public sealed record BackupCatalog(
    string Csv,
    IReadOnlyDictionary<string, byte[]> PhotosBySku,
    IReadOnlyList<BackupUnit> Units);

public sealed record BackupUnit(string Code, string Name, int DecimalPlaces);

/// <summary>The encrypted single-file backup (format in docs/SPRINT-09.md). Implemented over the SQLite database.</summary>
public interface IBackupArchive
{
    /// <summary>Writes a consistent snapshot of the database, the product photos and the field-encryption key, encrypted with the passphrase.</summary>
    Task<BackupManifest> WriteAsync(Stream output, string passphrase, BackupSource source, CancellationToken cancellationToken = default);

    /// <summary>Decrypts a file into a private work folder. Throws <see cref="BackupPassphraseException"/> for a wrong passphrase or a damaged file.</summary>
    Task<IOpenedBackup> OpenAsync(Stream input, string passphrase, CancellationToken cancellationToken = default);
}

/// <summary>A decrypted backup in the app's private work folder; deleted on dispose.</summary>
public interface IOpenedBackup : IAsyncDisposable
{
    BackupManifest Manifest { get; }

    /// <summary>True when the file was made by a newer app version whose database this app does not know yet.</summary>
    bool MadeByNewerApp { get; }

    /// <summary>
    /// Prepares the restore next to the device's database. It is applied the next time the database is opened
    /// (<c>DatabaseInitializer</c>), after a safety copy of the current database is made.
    /// </summary>
    Task StageRestoreAsync(PendingRestore restore, CancellationToken cancellationToken = default);

    /// <summary>Reads the file's products as catalog CSV, for "Import products from file".</summary>
    Task<BackupCatalog> ReadCatalogAsync(CancellationToken cancellationToken = default);
}

/// <summary>The restore that the database start-up applied and that still needs its last step (<see cref="PostRestoreHandler"/>).</summary>
public interface IRestoreState
{
    Task<PendingRestore?> GetAppliedAsync(CancellationToken cancellationToken = default);

    Task MarkFinishedAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// "Copy master data": removes every record that belongs to the source terminal or store (sales, stock movements, cash,
    /// readings, series, e-journal, ledgers, audit trail, sync queue) and zeroes stock quantities. Master data stays.
    /// </summary>
    Task ClearTerminalRecordsAsync(CancellationToken cancellationToken = default);

    /// <summary>Saves photos read from a backup file into the app's photo folder; returns the saved file name.</summary>
    Task<string> SavePhotoAsync(byte[] content, CancellationToken cancellationToken = default);
}

/// <summary>The passphrase for automatic backups, kept in the device's secure storage.</summary>
public interface IBackupSecretStore
{
    Task<string?> GetPassphraseAsync(CancellationToken cancellationToken = default);

    Task SetPassphraseAsync(string? passphrase, CancellationToken cancellationToken = default);
}

/// <summary>Wrong passphrase, or the file is damaged or not a backup file.</summary>
public sealed class BackupPassphraseException(string message, Exception? inner = null) : Exception(message, inner)
{
    public BackupPassphraseException() : this("Wrong passphrase, or the file is damaged.") { }
}

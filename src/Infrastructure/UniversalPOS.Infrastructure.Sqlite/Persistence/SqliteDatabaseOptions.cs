using Microsoft.Data.Sqlite;

namespace UniversalPOS.Infrastructure.Sqlite.Persistence;

public sealed class SqliteDatabaseOptions
{
    /// <summary>Full path of the database file (on the device: <c>FileSystem.AppDataDirectory</c>).</summary>
    public required string DatabasePath { get; init; }

    /// <summary>How many pre-migration backups to keep next to the database.</summary>
    public int BackupsToKeep { get; init; } = 5;

    /// <summary>Product photos folder (the app's <c>photos/</c>); included in backup files. Default: next to the database.</summary>
    public string? PhotosDirectory { get; init; }

    /// <summary>Private folder for backup files being written or opened; emptied after use. Default: next to the database.</summary>
    public string? BackupWorkDirectory { get; init; }

    /// <summary>PBKDF2 iterations for new backup files (tests use fewer).</summary>
    public int BackupKdfIterations { get; init; } = 310_000;

    internal string DatabaseDirectory => Path.GetDirectoryName(Path.GetFullPath(DatabasePath))!;

    internal string Photos => PhotosDirectory ?? Path.Combine(DatabaseDirectory, "photos");

    internal string BackupWork => BackupWorkDirectory ?? Path.Combine(DatabaseDirectory, "backup-work");

    /// <summary>A restore waiting to be applied: the re-keyed database file.</summary>
    internal string RestoreDatabasePath => DatabasePath + ".restore";

    /// <summary>A restore waiting to be applied: what to do (<c>PendingRestore</c> as JSON). Written last.</summary>
    internal string RestoreMarkerPath => DatabasePath + ".restore.json";

    /// <summary>Photos of a restore waiting to be applied.</summary>
    internal string RestorePhotosDirectory => Path.Combine(DatabaseDirectory, "restore-photos");

    /// <summary>Asks for the database to be put aside at the next start, because the device moves to another branch.</summary>
    internal string FreshStartMarkerPath => DatabasePath + ".fresh";

    /// <summary>A restore that was applied and still needs its last step.</summary>
    internal string RestoredMarkerPath => DatabasePath + ".restored.json";
}

/// <summary>
/// Holds the keyed connection string once <see cref="DatabaseInitializer"/> has loaded the key.
/// Using the database before initialization is a programming error and throws.
/// </summary>
public sealed class LocalConnectionStringProvider
{
    private string? _connectionString;

    public string ConnectionString =>
        _connectionString ?? throw new InvalidOperationException("Local database is not initialized. Call DatabaseInitializer.InitializeAsync first.");

    public bool IsInitialized => _connectionString is not null;

    internal void Set(string databasePath, string hexKey)
    {
        _connectionString = Build(databasePath, RawKey(hexKey));
    }

    /// <summary>
    /// SQLCipher raw-key form <c>x'64 hex chars'</c>: the random 256-bit key is used directly, skipping the
    /// passphrase KDF (which would cost ~0.5 s per connection on a low-end POS terminal).
    /// </summary>
    public static string RawKey(string hexKey)
    {
        if (hexKey.Length != 64 || !hexKey.All(Uri.IsHexDigit))
        {
            throw new ArgumentException("Database key must be 64 hex characters.", nameof(hexKey));
        }

        return $"x'{hexKey}'";
    }

    public static string Build(string databasePath, string? hexKey) => new SqliteConnectionStringBuilder
    {
        DataSource = databasePath,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Cache = SqliteCacheMode.Private,
        ForeignKeys = true,
        Pooling = true,
        Password = hexKey,
    }.ToString();
}
